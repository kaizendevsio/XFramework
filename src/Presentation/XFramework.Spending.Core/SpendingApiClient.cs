using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Spending.Contracts;

namespace XFramework.Spending.Core;

/// <summary>User-authenticated REST wrapper. Financial writes remain in Wallets.</summary>
public sealed class SpendingApiClient(HttpClient http, SpendingOptions options, ISessionStore store, TimeProvider clock)
{
    private readonly SemaphoreSlim _refreshGate = new(1, 1);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    { Converters = { new JsonStringEnumConverter() } };
    public SpendingSession? Session { get; private set; }
    public bool IsConfigured => options.IsConfigured;

    public async Task<SpendingCustomization> GetCustomizationAsync(CancellationToken ct = default) =>
        await SendAsync<SpendingCustomization>(options.WalletsApi, "api/wallets/spending/customization/get", HttpMethod.Post,
            new { metadata = Metadata() }, ct) ?? throw new SpendingException("Could not load your settings.");

    public async Task<SpendingCustomization> SaveCustomizationAsync(SpendingCustomization profile, CancellationToken ct = default) =>
        await SendAsync<SpendingCustomization>(options.WalletsApi, "api/wallets/spending/customization/save", HttpMethod.Post,
            new { profile, metadata = Metadata() }, ct) ?? throw new SpendingException("Could not save your settings.");

    public async Task<SpendingEntryAnnotation> AnnotateEntryAsync(SpendingEntryAnnotation annotation, CancellationToken ct = default) =>
        await SendAsync<SpendingEntryAnnotation>(options.WalletsApi, "api/wallets/spending/entries/annotate", HttpMethod.Post,
            new { annotation, metadata = Metadata() }, ct) ?? throw new SpendingException("Could not save the entry details.");

    public async Task RestoreAsync()
    {
        var saved = await store.ReadAsync();
        if (saved?.TenantId == options.TenantId) Session = saved;
        else await store.WriteAsync(null);
    }

    public async Task LoginAsync(string username, string password, CancellationToken ct = default)
    {
        if (!options.IsConfigured) throw new SpendingException("Your Spending sign-in role needs to be configured. You can explore the demo meanwhile.");
        if (string.IsNullOrWhiteSpace(username) || string.IsNullOrEmpty(password))
            throw new SpendingException("Enter your username and password.");
        using var response = await http.PostAsJsonAsync(options.Endpoint(options.IdentityApi, "api/auth/authenticate"),
            new { userName = username.Trim(), password, roleId = options.RoleId, authorizationType = 2,
                generateToken = true, persistentSession = false, metadata = Metadata() }, ct);
        await EnsureSuccessAsync(response);
        var auth = await response.Content.ReadFromJsonAsync<AuthResponse>(Json, ct);
        if (auth?.Credential?.TenantId != options.TenantId || auth.Identity?.TenantId != options.TenantId ||
            auth.Credential.Id == Guid.Empty || auth.SessionId == Guid.Empty || string.IsNullOrWhiteSpace(auth.AccessToken) ||
            string.IsNullOrWhiteSpace(auth.RefreshToken))
            throw new SpendingException("The sign-in response did not match your Spending workspace.");
        Session = new(auth.AccessToken, auth.RefreshToken, auth.SessionId, auth.Credential.Id, options.TenantId,
            auth.Identity.FullName ?? auth.Credential.UserName ?? username, clock.GetUtcNow().AddSeconds(auth.ExpiresIn));
        await store.WriteAsync(Session);
    }

    public async Task LogoutAsync(CancellationToken ct = default)
    {
        try
        {
            if (Session is { } session)
                await SendAsync<JsonElement>(options.IdentityApi, "api/auth/logout", HttpMethod.Post,
                    new { session.SessionId, session.CredentialId, metadata = Metadata() }, ct);
        }
        finally { Session = null; await store.WriteAsync(null); }
    }

    public async Task<(List<SpendingWallet> Wallets, List<WalletOption> Options)> GetWalletsAsync(CancellationToken ct = default)
    {
        await RefreshAsync(ct);
        var credential = Session!.CredentialId;
        var types = await GetReferencePagesAsync<WalletTypeDto>("api/wallet-types/", ct);
        var currencies = await GetReferencePagesAsync<CurrencyDto>("api/currencies/", ct);
        var choices = types.Where(x => x.IsEnabled && !x.IsDeleted).Select(x =>
        {
            var currency = currencies.FirstOrDefault(c => c.Id == x.CurrencyTypeId && c.IsEnabled && !c.IsDeleted);
            return currency is null || string.IsNullOrWhiteSpace(currency.CurrencyIsoCode3) ? null :
                new WalletOption(x.Id, x.Name, currency.Id, currency.CurrencyIsoCode3.ToUpperInvariant());
        }).OfType<WalletOption>().ToList();
        var rows = await SendAsync<List<WalletDto>>(options.WalletsApi, $"api/wallets/credential/{credential}", HttpMethod.Get, null, ct) ?? [];
        var profile = await GetCustomizationAsync(ct);
        var wallets = rows.Where(x => x.CredentialId == credential).Select(x =>
        {
            var type = choices.FirstOrDefault(t => t.Id == x.WalletTypeId);
            var presentation = profile.Wallets.FirstOrDefault(w => w.WalletId == x.Id);
            return new SpendingWallet(x.Id, x.WalletTypeId, presentation?.Name ?? type?.Name ?? x.WalletTypeName ?? "Wallet", type?.Currency ?? "Unknown", type?.CurrencyId ?? Guid.Empty, x.Balance, x.AvailableBalance);
        }).ToList();
        return (wallets, choices);
    }

    private async Task<List<T>> GetReferencePagesAsync<T>(string path, CancellationToken ct)
    {
        var all = new List<T>();
        for (var page = 1; page <= 100; page++)
        {
            // Generated catalog endpoints return a page as a plain JSON list, without a total count.
            var items = await SendAsync<List<T>>(options.WalletsApi, $"{path}?Page={page}&PageSize=100", HttpMethod.Get, null, ct) ?? [];
            all.AddRange(items);
            if (items.Count < 100) return all;
        }
        throw new SpendingException("There are too many wallet types to load. Ask your administrator to narrow the catalog.");
    }

    public async Task<List<SpendingEntry>> GetActivityAsync(DateTime month, IReadOnlyList<SpendingWallet> wallets, CancellationToken ct = default)
    {
        var start = DateTime.SpecifyKind(new DateTime(month.Year, month.Month, 1), DateTimeKind.Utc);
        var all = new List<SpendingEntry>();
        var profile = await GetCustomizationAsync(ct);
        for (var page = 1; page <= 100; page++)
        {
            var result = await SendAsync<ActivityPage>(options.WalletsApi, "api/wallets/spending/activity", HttpMethod.Post,
                new { from = start, to = start.AddMonths(1), page, pageSize = 100, metadata = Metadata() }, ct);
            foreach (var line in result?.Items ?? [])
            {
                var wallet = wallets.FirstOrDefault(x => x.Id == line.WalletId);
                if (wallet is null) continue;
                var (category, note) = SpendingCategories.Decode(line.Note);
                var kind = line.OperationType is 3 or 4 ? EntryKind.Transfer : line.OperationType is 1 or 9 ? EntryKind.Income :
                    line.OperationType is 2 or 10 ? EntryKind.Expense : EntryKind.Adjustment;
                var definition = profile.Categories.FirstOrDefault(x => line.CategoryId.HasValue ? x.Id == line.CategoryId :
                    x.Kind == kind.ToString() && (x.LegacyName == category || x.Name == category));
                all.Add(new(line.Id, line.OperationId, line.WalletId, new DateTimeOffset(DateTime.SpecifyKind(line.EffectiveAt ?? line.CreatedAt, DateTimeKind.Utc)),
                    kind, line.Amount, wallet.Currency, definition?.Name ?? category, line.AnnotationVersion > 0 ? line.Note ?? "" : note)
                { CategoryId = definition?.Id, LabelIds = line.LabelIds ?? [], AnnotationVersion = line.AnnotationVersion, Photos = line.Photos ?? [] });
            }
            if (result?.HasMore != true) return all.OrderByDescending(x => x.Date).ToList();
        }
        throw new SpendingException("This month has more than 10,000 entries. Use Wallets reporting for the full statement.");
    }

    public Task CreateWalletAsync(Guid typeId, CancellationToken ct = default) => WriteAsync("api/wallets", new
    { credentialId = RequireSession().CredentialId, walletTypeId = typeId, initialBalance = 0m, metadata = Metadata() }, ct);

    /// <summary>Records an entry; returns its ledger entry ID (empty if the server didn't say), e.g. to attach a photo next.</summary>
    public async Task<Guid> RecordAsync(EntryCommand command, SpendingWallet wallet, CancellationToken ct = default)
    {
        ValidateEntry(command, wallet);
        var saved = await SendAsync<SpendingEntryAnnotation>(options.WalletsApi, "api/wallets/spending/entries/record", HttpMethod.Post, new
        {
            walletId = wallet.Id, kind = command.Kind.ToString(), amount = command.Amount,
            command.CategoryId, command.Category, command.LabelIds, command.Note,
            command.EffectiveAt, idempotencyKey = command.Key, metadata = Metadata()
        }, ct);
        return saved?.EntryId ?? Guid.Empty;
    }

    /// <summary>
    /// Attaches a receipt photo to one of the user's entries: the raw image as the request body (never base64),
    /// JPEG, PNG or WebP, up to <see cref="SpendingPhotoLimits.MaxBytes"/>. The server checks ownership and the file.
    /// </summary>
    public async Task<SpendingPhoto> AttachPhotoAsync(Guid entryId, byte[] bytes, string contentType, CancellationToken ct = default)
    {
        if (entryId == Guid.Empty) throw new SpendingException("Save the entry before adding a photo.");
        if (bytes.Length == 0 || bytes.Length > SpendingPhotoLimits.MaxBytes) throw new SpendingException("Photos can be up to 10 MB.");
        if (contentType is not ("image/jpeg" or "image/png" or "image/webp")) throw new SpendingException("Choose a JPEG, PNG or WebP photo.");
        await RefreshAsync(ct);
        using var request = new HttpRequestMessage(HttpMethod.Post, options.Endpoint(options.WalletsApi, $"api/wallets/spending/entries/{entryId:D}/photos"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", RequireSession().AccessToken);
        request.Headers.Add("X-Tenant-Id", options.TenantId.ToString());
        request.Content = new ByteArrayContent(bytes);
        request.Content.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        using var response = await http.SendAsync(request, ct);
        if (response.StatusCode == HttpStatusCode.Unauthorized) { Session = null; await store.WriteAsync(null); }
        if (response.StatusCode == HttpStatusCode.RequestEntityTooLarge) throw new SpendingException("Photos can be up to 10 MB.");
        if (response.StatusCode == HttpStatusCode.UnsupportedMediaType) throw new SpendingException("Choose a JPEG, PNG or WebP photo.");
        await EnsureSuccessAsync(response, spendingRequest: true);
        var text = await response.Content.ReadAsStringAsync(ct);
        return JsonSerializer.Deserialize<SpendingPhoto>(text, Json) ?? throw new SpendingException("The photo was saved, but the reply couldn't be read. Refresh to see it.");
    }

    public Task RemovePhotoAsync(Guid entryId, Guid photoId, CancellationToken ct = default) =>
        WriteAsync("api/wallets/spending/entries/photos/remove", new { entryId, photoId, metadata = Metadata() }, ct);

    /// <summary>A short-lived signed URL for viewing one photo.</summary>
    public async Task<SpendingPhotoUrl> GetPhotoUrlAsync(Guid entryId, Guid photoId, CancellationToken ct = default) =>
        await SendAsync<SpendingPhotoUrl>(options.WalletsApi, "api/wallets/spending/entries/photos/url", HttpMethod.Post,
            new { entryId, photoId, metadata = Metadata() }, ct) ?? throw new SpendingException("The photo can't be opened right now.");

    public Task TransferAsync(TransferCommand command, SpendingWallet source, SpendingWallet target, CancellationToken ct = default)
    {
        ValidateTransfer(command, source, target);
        return WriteAsync("api/wallets/convert", new
        {
            credentialId = RequireSession().CredentialId, sourceWalletTypeId = source.WalletTypeId,
            targetWalletTypeId = target.WalletTypeId, currencyId = source.CurrencyId, amount = command.Amount,
            fee = 0m, remarks = "Spending | Transfer | Between my wallets", idempotencyKey = command.Key, metadata = Metadata()
        }, ct);
    }

    public static void ValidateEntry(EntryCommand command, SpendingWallet wallet)
    {
        if (command.WalletId != wallet.Id || command.Kind is not (EntryKind.Income or EntryKind.Expense)) throw new SpendingException("Choose a wallet and entry type.");
        if (wallet.CurrencyId == Guid.Empty) throw new SpendingException("This wallet needs a valid currency before you can record entries.");
        SpendingMoney.Validate(command.Amount, wallet.Currency);
        if (command.Note.Length > 200 || command.Category.Length > 40 || string.IsNullOrWhiteSpace(command.Category) || command.Category.Contains('|'))
            throw new SpendingException("Choose a category and keep the note under 200 characters.");
        if (string.IsNullOrWhiteSpace(command.Key)) throw new SpendingException("The entry could not be identified. Reopen the form.");
    }

    public static void ValidateTransfer(TransferCommand command, SpendingWallet source, SpendingWallet target)
    {
        if (source.Id == target.Id || source.Id != command.SourceWalletId || target.Id != command.TargetWalletId || source.WalletTypeId == target.WalletTypeId)
            throw new SpendingException("Choose two different wallets.");
        if (source.Currency != target.Currency || source.CurrencyId != target.CurrencyId || source.CurrencyId == Guid.Empty)
            throw new SpendingException("Transfers currently support wallets in the same currency.");
        SpendingMoney.Validate(command.Amount, source.Currency);
        if (string.IsNullOrWhiteSpace(command.Key)) throw new SpendingException("Reopen the transfer form and try again.");
    }

    private async Task WriteAsync(string path, object body, CancellationToken ct) => await SendAsync<JsonElement>(options.WalletsApi, path, HttpMethod.Post, body, ct);
    private SpendingSession RequireSession() => Session ?? throw new SpendingException("Sign in to continue.");
    private object Metadata() => new { requestedTenantId = options.TenantId, requestId = Guid.NewGuid(), operationName = "Spending" };

    private async Task RefreshAsync(CancellationToken ct)
    {
        await _refreshGate.WaitAsync(ct);
        try
        {
            var session = RequireSession();
            if (session.ExpiresAt > clock.GetUtcNow().AddSeconds(30)) return;
            using var response = await http.PostAsJsonAsync(options.Endpoint(options.IdentityApi, "api/auth/refresh"),
                new { session.AccessToken, session.RefreshToken, session.SessionId, metadata = Metadata() }, ct);
            if (!response.IsSuccessStatusCode) { Session = null; await store.WriteAsync(null); }
            await EnsureSuccessAsync(response);
            var refreshed = await response.Content.ReadFromJsonAsync<RefreshDto>(Json, ct);
            if (refreshed is null || refreshed.SessionId != session.SessionId || string.IsNullOrEmpty(refreshed.AccessToken) || string.IsNullOrEmpty(refreshed.RefreshToken))
            {
                Session = null;
                await store.WriteAsync(null);
                throw new SpendingException("Your session could not be renewed. Sign in again.");
            }
            Session = session with { AccessToken = refreshed.AccessToken, RefreshToken = refreshed.RefreshToken, ExpiresAt = clock.GetUtcNow().AddSeconds(refreshed.ExpiresIn) };
            await store.WriteAsync(Session);
        }
        finally { _refreshGate.Release(); }
    }

    private async Task<T?> SendAsync<T>(string root, string path, HttpMethod method, object? body, CancellationToken ct)
    {
        await RefreshAsync(ct);
        using var request = new HttpRequestMessage(method, options.Endpoint(root, path));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", RequireSession().AccessToken);
        request.Headers.Add("X-Tenant-Id", options.TenantId.ToString());
        if (body is not null) request.Content = JsonContent.Create(body);
        using var response = await http.SendAsync(request, ct);
        if (response.StatusCode == HttpStatusCode.Unauthorized) { Session = null; await store.WriteAsync(null); }
        await EnsureSuccessAsync(response, path.StartsWith("api/wallets/spending/", StringComparison.Ordinal));
        var text = await response.Content.ReadAsStringAsync(ct);
        return string.IsNullOrWhiteSpace(text) ? default : JsonSerializer.Deserialize<T>(text, Json);
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage response, bool spendingRequest = false)
    {
        if (response.IsSuccessStatusCode) return;
        if (spendingRequest && response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.NotFound or HttpStatusCode.Conflict)
        {
            // Spending endpoints return user-facing business failures as ProblemDetails.
            // Do not surface authentication failures or internal server exception payloads.
            try
            {
                using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                if (problem.RootElement.TryGetProperty("detail", out var detail) && detail.ValueKind == JsonValueKind.String &&
                    detail.GetString() is { Length: > 0 and <= 500 } message)
                    throw new SpendingException(message);
            }
            catch (JsonException) { }
        }
        throw new SpendingException(response.StatusCode switch
        {
            HttpStatusCode.Unauthorized => "Sign-in failed or your session expired. Please sign in again.",
            HttpStatusCode.Forbidden => "Your Spending role does not have access to this feature.",
            HttpStatusCode.NotFound => "This feature is not available on the connected backend. Check the Spending deployment.",
            HttpStatusCode.Conflict => "This request conflicts with an existing entry. Refresh and check your activity before trying again.",
            HttpStatusCode.BadRequest => "The wallet could not accept this request. Check the amount, available balance, and wallet rules.",
            HttpStatusCode.TooManyRequests => "Too many requests. Wait a moment and try again.",
            _ => "The service is temporarily unavailable. Please try again."
        });
    }

    private sealed record AuthResponse(IdentityDto? Identity, CredentialDto? Credential, string AccessToken, string RefreshToken, Guid SessionId, int ExpiresIn);
    private sealed record IdentityDto(Guid TenantId, string? FullName);
    private sealed record CredentialDto(Guid Id, Guid TenantId, string? UserName);
    private sealed record RefreshDto(string AccessToken, string RefreshToken, Guid SessionId, int ExpiresIn);
    private sealed record WalletDto(Guid Id, Guid CredentialId, Guid WalletTypeId, string? WalletTypeName, decimal Balance, decimal AvailableBalance);
    private sealed record WalletTypeDto(Guid Id, string Name, Guid? CurrencyTypeId, bool IsEnabled, bool IsDeleted);
    private sealed record CurrencyDto(Guid Id, string? CurrencyIsoCode3, bool IsEnabled, bool IsDeleted);
    private sealed record ActivityPage(List<ActivityDto> Items, bool HasMore);
    private sealed record ActivityDto(Guid Id, Guid OperationId, Guid WalletId, DateTime CreatedAt, int OperationType, decimal Amount, string? Note,
        DateTime? EffectiveAt = null, Guid? CategoryId = null, List<Guid>? LabelIds = null, int AnnotationVersion = 0,
        List<SpendingPhoto>? Photos = null);
}
