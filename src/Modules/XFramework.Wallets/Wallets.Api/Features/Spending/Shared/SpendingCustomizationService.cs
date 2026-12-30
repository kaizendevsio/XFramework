using System.Text.Json;
using System.Text.RegularExpressions;
using Npgsql;
using Spending.Contracts;
using Wallets.Api.Services;
using XFramework.Core.Patterns;
using XFramework.Domain.Shared.Contracts.Requests;

namespace Wallets.Api.Features.Spending.Shared;

public sealed class SpendingCustomizationService(DbContext db, IWalletRequestContextResolver resolver,
    IWalletFeatureGateService features, IWalletOperationsService operations)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private async Task<Result<WalletRequestContext>> OwnerAsync(RequestBase request, CancellationToken ct)
    {
        var result = resolver.Resolve(request);
        if (!result.IsSuccess) return result;
        if (result.Data!.ActorCredentialId is not { } owner || owner == Guid.Empty)
            return Result<WalletRequestContext>.Forbidden("A signed-in owner is required.");
        var feature = await features.EnsureEnabledAsync(result.Data.TenantId, TenantModuleFeatureKeys.Wallets, ct);
        return feature.IsSuccess ? result : Result<WalletRequestContext>.Failure(feature.Message!, feature.StatusCode);
    }

    public async Task<Result<SpendingCustomization>> GetAsync(GetSpendingCustomizationRequest request, CancellationToken ct)
    {
        var owner = await OwnerAsync(request, ct);
        if (!owner.IsSuccess) return Result<SpendingCustomization>.Failure(owner.Message!, owner.StatusCode);
        return Result<SpendingCustomization>.Success(await ReadAsync(owner.Data!, ct));
    }

    private async Task<SpendingCustomization> ReadAsync(WalletRequestContext context, CancellationToken ct)
    {
        var row = await db.Set<SpendingProfile>().AsNoTracking()
            .Where(x => x.TenantId == context.TenantId && x.OwnerId == context.ActorCredentialId)
            .Select(x => new { x.Document, x.Version }).SingleOrDefaultAsync(ct);
        return row is null ? SpendingCustomization.CreateDefault() :
            JsonSerializer.Deserialize<SpendingCustomization>(row.Document, Json)! with { Version = row.Version };
    }

    public async Task<Result<SpendingCustomization>> SaveAsync(SaveSpendingCustomizationRequest request, CancellationToken ct)
    {
        var owner = await OwnerAsync(request, ct);
        if (!owner.IsSuccess) return Result<SpendingCustomization>.Failure(owner.Message!, owner.StatusCode);
        var context = owner.Data!;
        var p = request.Profile;
        var error = Validate(p);
        if (error is not null) return Result<SpendingCustomization>.Failure(error, 400);
        var current = await ReadAsync(context, ct);
        if (p.Version != current.Version) return Result<SpendingCustomization>.Conflict("Settings changed on another device. Reload before saving.");
        // Category/label archival preserves all historical references and stable legacy mappings.
        if (current.Categories.Any(old => !p.Categories.Any(x => x.Id == old.Id && x.Kind == old.Kind && x.LegacyName == old.LegacyName)) ||
            current.Labels.Any(old => !p.Labels.Any(x => x.Id == old.Id)))
            return Result<SpendingCustomization>.Failure("Archive categories and labels instead of deleting them; their type and history mapping cannot change.", 400);
        var ids = p.Wallets.Select(x => x.WalletId).Concat(p.Budgets.SelectMany(x => x.WalletIds))
            .Concat(p.Preferences.DefaultWalletId is { } defaultId ? [defaultId] : Array.Empty<Guid>()).Distinct().ToArray();
        // Previously validated references remain historical filters if a wallet is deleted.
        // Removing those filters would silently broaden budgets; validating them again would block unrelated edits.
        var existingIds = current.Wallets.Select(x => x.WalletId).Concat(current.Budgets.SelectMany(x => x.WalletIds))
            .Concat(current.Preferences.DefaultWalletId is { } previousDefault ? [previousDefault] : Array.Empty<Guid>());
        var addedIds = ids.Except(existingIds).ToArray();
        if (await db.Set<Wallet>().CountAsync(x => x.TenantId == context.TenantId && x.CredentialId == context.ActorCredentialId && addedIds.Contains(x.Id) && !x.IsDeleted, ct) != addedIds.Length)
            return Result<SpendingCustomization>.Failure("Choose your own wallets.", 400);

        var saved = p with { Version = current.Version + 1 };
        var document = JsonSerializer.Serialize(saved, Json);
        if (document.Length > 256_000) return Result<SpendingCustomization>.Failure("Settings exceed the supported size.", 400);
        var row = await db.Set<SpendingProfile>().AsTracking().SingleOrDefaultAsync(x =>
            x.TenantId == context.TenantId && x.OwnerId == context.ActorCredentialId, ct);
        if (row is null)
        {
            row = new() { TenantId = context.TenantId, OwnerId = context.ActorCredentialId!.Value };
            db.Add(row);
        }
        else if (row.Version != current.Version) return Result<SpendingCustomization>.Conflict("Settings changed. Reload before saving.");
        row.Document = document;
        row.Version = saved.Version;
        row.ModifiedAt = DateTime.UtcNow;
        if (!await SaveVersionAsync(ct)) return Result<SpendingCustomization>.Conflict("Settings changed. Reload before saving.");
        return Result<SpendingCustomization>.Success(saved);
    }

    public async Task<Result<SpendingEntryAnnotation>> AnnotateAsync(AnnotateSpendingEntryRequest request, CancellationToken ct)
    {
        var owner = await OwnerAsync(request, ct);
        if (!owner.IsSuccess) return Result<SpendingEntryAnnotation>.Failure(owner.Message!, owner.StatusCode);
        var c = owner.Data!;
        var a = request.Annotation;
        if (a is null || a.EntryId == Guid.Empty || a.Version < 0 || a.Version == int.MaxValue || a.Note is null || a.Note.Length > 200 ||
            a.LabelIds is null || a.LabelIds.Count > 20 || a.LabelIds.Distinct().Count() != a.LabelIds.Count ||
            a.EffectiveAt.Kind != DateTimeKind.Utc || a.EffectiveAt < new DateTime(1900, 1, 1, 0, 0, 0, DateTimeKind.Utc) || a.EffectiveAt > DateTime.UtcNow.AddMinutes(1))
            return Result<SpendingEntryAnnotation>.Failure("Check the entry date, note and labels.", 400);
        var entry = await db.Set<WalletLedgerEntry>().Where(x => x.Id == a.EntryId && x.TenantId == c.TenantId && !x.IsDeleted &&
                x.Wallet != null && x.Wallet.TenantId == c.TenantId && x.Wallet.CredentialId == c.ActorCredentialId && !x.Wallet.IsDeleted &&
                x.Operation.TenantId == c.TenantId && !x.Operation.IsDeleted && x.BalanceBucket == WalletBalanceBucket.Available)
            .Select(x => new { Type = (int)x.Operation.OperationType }).SingleOrDefaultAsync(ct);
        if (entry is null) return Result<SpendingEntryAnnotation>.NotFound("Entry not found.");
        var profile = await ReadAsync(c, ct);
        var kind = entry.Type is 1 or 9 ? "Income" : entry.Type is 2 or 10 ? "Expense" : null;
        if (a.CategoryId is { } categoryId && !profile.Categories.Any(x => x.Id == categoryId && x.Kind == kind) ||
            a.LabelIds.Any(id => !profile.Labels.Any(x => x.Id == id)))
            return Result<SpendingEntryAnnotation>.Failure("Choose your own category and labels of the correct entry type.", 400);
        var row = await db.Set<SpendingAnnotation>().AsTracking().SingleOrDefaultAsync(x =>
            x.TenantId == c.TenantId && x.OwnerId == c.ActorCredentialId && x.EntryId == a.EntryId, ct);
        if ((row?.Version ?? 0) != a.Version) return Result<SpendingEntryAnnotation>.Conflict("This entry changed. Reload before saving.");
        if (row is null)
        {
            row = new() { TenantId = c.TenantId, OwnerId = c.ActorCredentialId!.Value, EntryId = a.EntryId };
            db.Add(row);
        }
        row.Version = a.Version + 1;
        row.Note = a.Note.Trim();
        row.CategoryId = a.CategoryId;
        row.LabelIds = a.LabelIds.ToArray();
        row.EffectiveAt = a.EffectiveAt;
        row.ModifiedAt = DateTime.UtcNow;
        if (!await SaveVersionAsync(ct)) return Result<SpendingEntryAnnotation>.Conflict("This entry changed. Reload before saving.");
        return Result<SpendingEntryAnnotation>.Success(a with { Version = row.Version, Note = row.Note });
    }

    private async Task<bool> SaveVersionAsync(CancellationToken ct)
    {
        try { await db.SaveChangesAsync(ct); return true; }
        catch (DbUpdateConcurrencyException) { db.ChangeTracker.Clear(); return false; }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        { db.ChangeTracker.Clear(); return false; }
    }

    public async Task<Result<SpendingEntryAnnotation>> RecordAsync(RecordSpendingEntryRequest request, CancellationToken ct)
    {
        var owner = await OwnerAsync(request, ct);
        if (!owner.IsSuccess) return Result<SpendingEntryAnnotation>.Failure(owner.Message!, owner.StatusCode);
        var c = owner.Data!;
        if (request.Kind is not ("Income" or "Expense") || request.Amount <= 0 || request.Amount > 1_000_000_000m ||
            string.IsNullOrWhiteSpace(request.IdempotencyKey) || request.IdempotencyKey.Length > 100 || request.Note is null || request.Note.Length > 200 ||
            request.LabelIds is null || request.LabelIds.Count > 20 || request.LabelIds.Distinct().Count() != request.LabelIds.Count ||
            request.EffectiveAt is { } date && (date.Kind != DateTimeKind.Utc || date.Year < 1900 || date > DateTime.UtcNow.AddMinutes(1)))
            return Result<SpendingEntryAnnotation>.Failure("Check the entry amount, date, note and labels.", 400);
        var wallet = await db.Set<Wallet>().Where(x => x.Id == request.WalletId && x.TenantId == c.TenantId && x.CredentialId == c.ActorCredentialId && !x.IsDeleted)
            .Select(x => new { x.WalletTypeId, CurrencyId = x.WalletType!.CurrencyTypeId, Currency = x.WalletType.CurrencyType!.CurrencyIsoCode3 }).SingleOrDefaultAsync(ct);
        if (wallet?.CurrencyId is not { } currencyId || wallet.WalletTypeId is not { } typeId || string.IsNullOrEmpty(wallet.Currency))
            return Result<SpendingEntryAnnotation>.NotFound("Choose your own wallet with a currency.");
        var precision = wallet.Currency switch { "JPY" or "KRW" => 0, "KWD" or "BHD" or "JOD" or "OMR" or "TND" => 3, _ => 2 };
        if (decimal.Round(request.Amount, precision) != request.Amount) return Result<SpendingEntryAnnotation>.Failure("The amount has too many decimal places for this currency.", 400);
        var profile = await ReadAsync(c, ct);
        var category = profile.Categories.FirstOrDefault(x => x.Kind == request.Kind && (request.CategoryId.HasValue ? x.Id == request.CategoryId : x.Name == request.Category || x.LegacyName == request.Category));
        if (category is null || request.LabelIds.Any(id => !profile.Labels.Any(x => x.Id == id)))
            return Result<SpendingEntryAnnotation>.Failure("Choose your own category and labels.", 400);

        // Include all user intent in the ledger's request hash. Null date stays null for retry stability.
        var remarks = "SpendingV2 | " + JsonSerializer.Serialize(new { request.Category, request.CategoryId, request.Note, request.LabelIds, request.EffectiveAt }, Json);
        Result posted = request.Kind == "Income"
            ? await operations.IncrementBalanceAsync(new() { WalletId = request.WalletId, WalletTypeId = typeId, CredentialId = c.ActorCredentialId!.Value,
                CurrencyId = currencyId, Amount = request.Amount, Remarks = remarks, IdempotencyKey = request.IdempotencyKey, Metadata = request.Metadata }, ct)
            : await operations.DecrementBalanceAsync(new() { WalletId = request.WalletId, WalletTypeId = typeId, CredentialId = c.ActorCredentialId!.Value,
                CurrencyId = currencyId, Amount = request.Amount, Remarks = remarks, IdempotencyKey = request.IdempotencyKey, Metadata = request.Metadata }, ct);
        if (!posted.IsSuccess) return Result<SpendingEntryAnnotation>.Failure(posted.Message!, posted.StatusCode);
        var entry = await db.Set<WalletLedgerEntry>().Where(x => x.TenantId == c.TenantId && x.WalletId == request.WalletId &&
                x.Operation.TenantId == c.TenantId && x.Operation.IdempotencyKey == request.IdempotencyKey &&
                x.BalanceBucket == WalletBalanceBucket.Available && x.EntryKind == WalletLedgerEntryKind.Principal)
            .Select(x => new { x.Id, x.CreatedAt }).SingleOrDefaultAsync(ct);
        if (entry is null) return Result<SpendingEntryAnnotation>.Failure("The entry was recorded, but details are not ready. Retry with the same request key.", 503);
        var existing = await db.Set<SpendingAnnotation>().Where(x => x.TenantId == c.TenantId && x.OwnerId == c.ActorCredentialId && x.EntryId == entry.Id)
            .Select(x => new SpendingEntryAnnotation { EntryId = x.EntryId, Version = x.Version, CategoryId = x.CategoryId, LabelIds = x.LabelIds.ToList(), Note = x.Note, EffectiveAt = x.EffectiveAt }).SingleOrDefaultAsync(ct);
        // Replays never overwrite metadata subsequently edited by the owner.
        if (existing is not null) return Result<SpendingEntryAnnotation>.Success(existing);
        return await AnnotateAsync(new() { Metadata = request.Metadata, Annotation = new()
        { EntryId = entry.Id, CategoryId = category.Id, LabelIds = request.LabelIds, Note = request.Note, EffectiveAt = request.EffectiveAt ?? entry.CreatedAt } }, ct);
    }

    public static string? Validate(SpendingCustomization? p)
    {
        if (p is null || p.Version < 0 || p.Version == int.MaxValue || p.Categories is null || p.Labels is null || p.Wallets is null || p.Budgets is null || p.Preferences is null ||
            p.Categories.Count > 200 || p.Labels.Count > 200 || p.Wallets.Count > 200 || p.Budgets.Count > 100)
            return "Too many settings or an invalid version.";
        static bool Name(string? s) => !string.IsNullOrWhiteSpace(s) && s.Length <= 40 && !s.Contains('|');
        static bool Color(string? s) => s is not null && Regex.IsMatch(s, "^#[0-9a-fA-F]{6}$");
        static bool Icon(string? s) => s is not null && Regex.IsMatch(s, "^[A-Za-z][A-Za-z0-9]{0,39}$");
        static bool Currency(string? s) => s is not null && Regex.IsMatch(s, "^[A-Z]{3}$");
        static bool Unique(IEnumerable<Guid> values) { var ids = values.ToArray(); return ids.All(x => x != Guid.Empty) && ids.Distinct().Count() == ids.Length; }
        if (p.Categories.Any(x => x is null || !Name(x.Name) || x.Kind is not ("Expense" or "Income") || !Color(x.Color) || !Icon(x.Icon) || x.Order is < 0 or > 10000 || x.LegacyName?.Length > 40) ||
            !Unique(p.Categories.Select(x => x.Id)) || p.Categories.Where(x => !x.Archived).GroupBy(x => $"{x.Kind}:{x.Name.Trim().ToUpperInvariant()}").Any(x => x.Count() > 1))
            return "Categories need unique names, a type, color and icon.";
        if (p.Labels.Any(x => x is null || !Name(x.Name) || !Color(x.Color)) || !Unique(p.Labels.Select(x => x.Id)) ||
            p.Labels.Where(x => !x.Archived).GroupBy(x => x.Name.Trim().ToUpperInvariant()).Any(x => x.Count() > 1)) return "Labels need unique names and colors.";
        if (p.Wallets.Any(x => x is null || !Name(x.Name) || !Color(x.Color) || !Icon(x.Icon) || x.Order is < 0 or > 10000) || !Unique(p.Wallets.Select(x => x.WalletId))) return "Check wallet names, colors and order.";
        if (!Currency(p.Preferences.MainCurrency) || p.Preferences.MonthStartDay is < 1 or > 28 ||
            p.Preferences.NumberFormat is not ("en-US" or "en-GB" or "de-DE" or "fr-FR" or "ja-JP")) return "Choose a supported currency, number format and month start day (1–28).";
        if (!Unique(p.Budgets.Select(x => x?.Id ?? Guid.Empty)) || p.Budgets.Any(b => b is null || !Name(b.Name) || !Currency(b.Currency) || b.Amount <= 0 || b.Amount > 1_000_000_000m ||
            b.From.Kind != DateTimeKind.Utc || b.To.Kind != DateTimeKind.Utc || b.From >= b.To || b.To - b.From > TimeSpan.FromDays(366) ||
            b.WalletIds is null || b.CategoryIds is null || b.LabelIds is null || b.WalletIds.Count > 200 || b.CategoryIds.Count > 200 || b.LabelIds.Count > 200 ||
            !Unique(b.WalletIds) || !Unique(b.CategoryIds) || !Unique(b.LabelIds) ||
            b.CategoryIds.Any(id => !p.Categories.Any(x => x.Id == id && x.Kind == "Expense")) || b.LabelIds.Any(id => !p.Labels.Any(x => x.Id == id)))) return "Check budget amounts, periods and filters.";
        return null;
    }
}
