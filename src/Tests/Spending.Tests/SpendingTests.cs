using System.Net;
using System.Text.Json;
using FluentAssertions;
using NUnit.Framework;
using XFramework.Spending.Core;

namespace Spending.Tests;

public sealed class SpendingTests
{
    [Test]
    public void Summary_DoesNotMixCurrenciesOrTreatTransfersAsSpending()
    {
        SpendingWallet[] wallets = [Wallet("SGD", 100), Wallet("USD", 700)];
        SpendingEntry[] entries = [Entry("SGD", EntryKind.Income, 80), Entry("SGD", EntryKind.Expense, 25),
            Entry("SGD", EntryKind.Transfer, 30), Entry("USD", EntryKind.Income, 999)];
        SpendingSummary.Calculate(wallets, entries, "SGD").Should().Be(new SpendingSummary(100, 80, 25));
    }

    [TestCase("JPY", 1.5)]
    [TestCase("SGD", 0)]
    [TestCase("SGD", -2)]
    [TestCase("SGD", 1.001)]
    public void Entry_RejectsInvalidMoney(string currency, decimal amount) =>
        FluentActions.Invoking(() => SpendingMoney.Validate(amount, currency)).Should().Throw<SpendingException>();

    [Test]
    public void CategoryNotes_RoundTripIncludingDelimiterInNote()
    {
        SpendingCategories.Decode(SpendingCategories.Encode("Food & drink", "Lunch | coffee"))
            .Should().Be(("Food & drink", "Lunch | coffee"));
    }

    [Test]
    public void Transfers_RejectCrossCurrencyAndSameWallet()
    {
        var source = Wallet("SGD", 100);
        var target = Wallet("USD", 100);
        FluentActions.Invoking(() => SpendingApiClient.ValidateTransfer(new(source.Id, target.Id, 10, "key"), source, target))
            .Should().Throw<SpendingException>();
        FluentActions.Invoking(() => SpendingApiClient.ValidateTransfer(new(source.Id, source.Id, 10, "key"), source, source))
            .Should().Throw<SpendingException>();
    }

    [Test]
    public async Task Login_RejectsAnotherTenantWithoutPersistingTokens()
    {
        var options = Options();
        var store = new MemorySessionStore();
        var client = new SpendingApiClient(new HttpClient(new Handler(_ => Json(new
        {
            identity = new { tenantId = Guid.NewGuid(), fullName = "Other" },
            credential = new { id = Guid.NewGuid(), tenantId = Guid.NewGuid() },
            accessToken = "test", refreshToken = "test", sessionId = Guid.NewGuid(), expiresIn = 3600
        }))), options, store, TimeProvider.System);
        await FluentActions.Awaiting(() => client.LoginAsync("user", "test-password")).Should().ThrowAsync<SpendingException>();
        client.Session.Should().BeNull();
        (await store.ReadAsync()).Should().BeNull();
    }

    [Test]
    public async Task Writes_ReuseCallerIdempotencyKeyAndSendBearerWithFixedTenant()
    {
        var options = Options();
        var store = new MemorySessionStore();
        var credential = Guid.NewGuid();
        await store.WriteAsync(new("test-access", "test-refresh", Guid.NewGuid(), credential, options.TenantId, "Test", DateTimeOffset.UtcNow.AddHours(1)));
        var bodies = new List<string>();
        var client = new SpendingApiClient(new HttpClient(new Handler(async request =>
        {
            request.RequestUri!.AbsolutePath.Should().Be("/api/wallets/spending/entries/record");
            request.Headers.Authorization!.Parameter.Should().Be("test-access");
            request.Headers.GetValues("X-Tenant-Id").Single().Should().Be(options.TenantId.ToString());
            bodies.Add(await request.Content!.ReadAsStringAsync());
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        })), options, store, TimeProvider.System);
        await client.RestoreAsync();
        var wallet = Wallet("SGD", 100);
        var command = new EntryCommand(wallet.Id, EntryKind.Expense, 12.50m, "Food & drink", "Lunch", "same-entry-key");
        await client.RecordAsync(command, wallet);
        await client.RecordAsync(command, wallet);
        foreach (var body in bodies)
        {
            using var json = JsonDocument.Parse(body);
            json.RootElement.GetProperty("idempotencyKey").GetString().Should().Be(command.Key);
            json.RootElement.TryGetProperty("credentialId", out _).Should().BeFalse("the server derives the owner");
            json.RootElement.GetProperty("category").GetString().Should().Be("Food & drink");
            json.RootElement.GetProperty("note").GetString().Should().Be("Lunch");
        }
    }

    [Test]
    public void PlainHttp_RequiresExplicitDevelopmentOptIn()
    {
        FluentActions.Invoking(() => Options().Endpoint("http://example.test/", "api/wallets"))
            .Should().Throw<SpendingException>();
    }

    [Test]
    public async Task Activity_ReadsAllPages_WithUtcExclusiveMonthAndTransferClassification()
    {
        var options = Options();
        var wallet = Wallet("SGD", 100);
        var store = new MemorySessionStore();
        await store.WriteAsync(new("test-access", "test-refresh", Guid.NewGuid(), Guid.NewGuid(), options.TenantId, "Test", DateTimeOffset.UtcNow.AddHours(1)));
        var requests = 0;
        var client = new SpendingApiClient(new HttpClient(new Handler(async request =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("customization/get")) return Json(Spending.Contracts.SpendingCustomization.CreateDefault());
            using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync());
            json.RootElement.GetProperty("from").GetDateTime().Should().Be(new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc));
            json.RootElement.GetProperty("to").GetDateTime().Should().Be(new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc));
            var page = ++requests;
            json.RootElement.GetProperty("page").GetInt32().Should().Be(page);
            return Json(new
            {
                items = new[] { new { id = Guid.NewGuid(), operationId = Guid.NewGuid(), walletId = wallet.Id,
                    createdAt = new DateTime(2026, 11, page, 0, 0, 0, DateTimeKind.Utc), operationType = page == 1 ? 2 : 4,
                    amount = 12m, note = "Spending | Food & drink | Lunch" } },
                hasMore = page == 1
            });
        })), options, store, TimeProvider.System);
        await client.RestoreAsync();
        var activity = await client.GetActivityAsync(new DateTime(2026, 11, 15), [wallet]);
        requests.Should().Be(2);
        activity.Select(x => x.Kind).Should().Equal(EntryKind.Transfer, EntryKind.Expense);
        activity.Should().OnlyContain(x => x.Currency == "SGD" && x.Note == "Lunch");
    }

    [Test]
    public async Task CustomizationConflict_ShowsActionableServerMessage()
    {
        var options = Options();
        var store = new MemorySessionStore();
        await store.WriteAsync(new("test-access", "test-refresh", Guid.NewGuid(), Guid.NewGuid(), options.TenantId, "Test", DateTimeOffset.UtcNow.AddHours(1)));
        var client = new SpendingApiClient(new HttpClient(new Handler(_ => new HttpResponseMessage(HttpStatusCode.Conflict)
        {
            Content = new StringContent("{\"detail\":\"Settings changed on another device. Reload before saving.\"}")
        })), options, store, TimeProvider.System);
        await client.RestoreAsync();
        await FluentActions.Awaiting(() => client.SaveCustomizationAsync(Spending.Contracts.SpendingCustomization.CreateDefault()))
            .Should().ThrowAsync<SpendingException>().WithMessage("Settings changed on another device. Reload before saving.");
    }

    [Test]
    public async Task InvalidRefresh_ClearsSessionWithoutSendingFinancialWrite()
    {
        var options = Options();
        var store = new MemorySessionStore();
        await store.WriteAsync(new("expired", "test-refresh", Guid.NewGuid(), Guid.NewGuid(), options.TenantId, "Test", DateTimeOffset.UtcNow.AddMinutes(-1)));
        var requests = 0;
        var client = new SpendingApiClient(new HttpClient(new Handler(request =>
        {
            requests++;
            request.RequestUri!.AbsolutePath.Should().Be("/api/auth/refresh");
            return Json(new { accessToken = "new", refreshToken = "new", sessionId = Guid.NewGuid(), expiresIn = 3600 });
        })), options, store, TimeProvider.System);
        await client.RestoreAsync();
        await FluentActions.Awaiting(() => client.CreateWalletAsync(Guid.NewGuid())).Should().ThrowAsync<SpendingException>();
        requests.Should().Be(1);
        client.Session.Should().BeNull();
        (await store.ReadAsync()).Should().BeNull();
    }

    [Test]
    public async Task WalletCatalog_ReadsGeneratedListPagesAndMapsCurrencyFromLaterPage()
    {
        var options = Options();
        var wallet = Wallet("SGD", 100);
        var store = new MemorySessionStore();
        var credentialId = Guid.NewGuid();
        await store.WriteAsync(new("test-access", "test-refresh", Guid.NewGuid(), credentialId, options.TenantId, "Test", DateTimeOffset.UtcNow.AddHours(1)));
        var currencyPages = 0;
        var client = new SpendingApiClient(new HttpClient(new Handler(request =>
        {
            var uri = request.RequestUri!;
            if (uri.AbsolutePath == "/api/wallet-types/")
                return Json(new[] { new { id = wallet.WalletTypeId, name = "Everyday", currencyTypeId = wallet.CurrencyId, isEnabled = true, isDeleted = false } });
            if (uri.AbsolutePath == "/api/currencies/")
            {
                currencyPages++;
                uri.Query.Should().Be($"?Page={currencyPages}&PageSize=100");
                return Json(currencyPages == 1
                    ? Enumerable.Range(0, 100).Select(_ => new { id = Guid.NewGuid(), currencyIsoCode3 = "USD", isEnabled = true, isDeleted = false }).ToArray()
                    : [new { id = wallet.CurrencyId, currencyIsoCode3 = "SGD", isEnabled = true, isDeleted = false }]);
            }
            if (uri.AbsolutePath == $"/api/wallets/credential/{credentialId}")
                return Json(new[] { new { wallet.Id, credentialId, wallet.WalletTypeId, wallet.Balance, wallet.AvailableBalance } });
            uri.AbsolutePath.Should().Be("/api/wallets/spending/customization/get");
            return Json(Spending.Contracts.SpendingCustomization.CreateDefault());
        })), options, store, TimeProvider.System);
        await client.RestoreAsync();

        var result = await client.GetWalletsAsync();

        currencyPages.Should().Be(2);
        result.Wallets.Should().ContainSingle().Which.Should().Be(wallet with { Name = "Everyday" });
        result.Options.Should().ContainSingle().Which.Currency.Should().Be("SGD");
    }

    private static SpendingOptions Options() => new() { RoleId = Guid.NewGuid(), WalletsApi = "https://wallets.example.test/", IdentityApi = "https://identity.example.test/" };
    private static SpendingWallet Wallet(string currency, decimal balance) => new(Guid.NewGuid(), Guid.NewGuid(), "Wallet", currency, Guid.NewGuid(), balance, balance);
    private static SpendingEntry Entry(string currency, EntryKind kind, decimal amount) => new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), DateTimeOffset.UtcNow, kind, amount, currency, "Other", "Test");
    private static HttpResponseMessage Json(object value) => new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(value), System.Text.Encoding.UTF8, "application/json") };
    private sealed class Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        public Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : this(r => Task.FromResult(respond(r))) { }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => respond(request);
    }
}
