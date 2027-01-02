using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Spending.Contracts;
using Wallets.Domain.Shared.Contracts;
using Wallets.Domain.Shared.Contracts.Requests;

namespace Wallets.IntegrationTests.Tests;

[TestFixture, NonParallelizable]
public sealed class SpendingCustomizationTests : WalletsTestBase
{
    [Test]
    public async Task Profile_Persists_RejectsStaleUpdates_AndIsOwnerScoped()
    {
        var owner = await SeedCredential();
        var other = await SeedCredential();
        using (WalletsTestFixture.PushActor(owner.Id))
        {
            var initial = await WalletsTestFixture.ServiceWrapper.GetSpendingCustomization(new() { Metadata = CreateMetadata() });
            initial.IsSuccess.Should().BeTrue(initial.Message);
            var profile = initial.Response! with { Labels = [new() { Id = Guid.NewGuid(), Name = "Holiday", Color = "#335577" }] };
            profile.Categories[0] = profile.Categories[0] with { Name = "Dining", Color = "#a23412" };
            var saved = await WalletsTestFixture.ServiceWrapper.SaveSpendingCustomization(new() { Profile = profile, Metadata = CreateMetadata() });
            saved.IsSuccess.Should().BeTrue(saved.Message);
            saved.Response!.Version.Should().Be(1);
            var stale = await WalletsTestFixture.ServiceWrapper.SaveSpendingCustomization(new() { Profile = profile, Metadata = CreateMetadata() });
            stale.HttpStatusCode.Should().Be(HttpStatusCode.Conflict);
            var read = await WalletsTestFixture.ServiceWrapper.GetSpendingCustomization(new() { Metadata = CreateMetadata() });
            read.Response!.Categories[0].Name.Should().Be("Dining");
            read.Response.Labels.Should().ContainSingle(x => x.Name == "Holiday");
            var spoof = CreateMetadata(); spoof.RequestedTenantId = Guid.NewGuid();
            (await WalletsTestFixture.ServiceWrapper.GetSpendingCustomization(new() { Metadata = spoof })).HttpStatusCode.Should().Be(HttpStatusCode.Forbidden);
        }
        using (WalletsTestFixture.PushActor(other.Id))
        {
            var read = await WalletsTestFixture.ServiceWrapper.GetSpendingCustomization(new() { Metadata = CreateMetadata() });
            read.Response!.Version.Should().Be(0);
            read.Response.Labels.Should().BeEmpty();
        }
    }

    [Test]
    public async Task Profile_RejectsForeignWallets_AndDestructiveCategoryRemoval()
    {
        var owner = await SeedCredential();
        var other = await SeedCredential();
        var wallet = await SeedWallet(other.Id);
        using var actor = WalletsTestFixture.PushActor(owner.Id);
        var p = SpendingCustomization.CreateDefault();
        p.Wallets.Add(new() { WalletId = wallet.Id, Name = "Not mine" });
        (await WalletsTestFixture.ServiceWrapper.SaveSpendingCustomization(new() { Profile = p, Metadata = CreateMetadata() })).IsSuccess.Should().BeFalse();
        p.Wallets.Clear(); p.Categories.RemoveAt(0);
        (await WalletsTestFixture.ServiceWrapper.SaveSpendingCustomization(new() { Profile = p, Metadata = CreateMetadata() })).IsSuccess.Should().BeFalse();
    }

    [Test]
    public async Task Profile_HistoricalWalletFilterSurvivesDeletion_WithoutBlockingOtherEdits()
    {
        var owner = await SeedCredential();
        var wallet = await SeedWallet(owner.Id);
        using var actor = WalletsTestFixture.PushActor(owner.Id);
        var p = SpendingCustomization.CreateDefault() with
        {
            Wallets = [new() { WalletId = wallet.Id, Name = "Old savings" }],
            Budgets = [new() { Id = Guid.NewGuid(), Name = "Old budget", Currency = "USD", Amount = 100,
                From = DateTime.UtcNow.Date.AddDays(-10), To = DateTime.UtcNow.Date, WalletIds = [wallet.Id] }]
        };
        var saved = await WalletsTestFixture.ServiceWrapper.SaveSpendingCustomization(new() { Profile = p, Metadata = CreateMetadata() });
        saved.IsSuccess.Should().BeTrue(saved.Message);
        await using (var db = CreateDbContext())
        {
            await db.Set<Wallet>().Where(x => x.Id == wallet.Id).ExecuteUpdateAsync(s => s.SetProperty(x => x.IsDeleted, true));
        }
        var changed = saved.Response! with { Preferences = saved.Response.Preferences with { HideAmounts = true } };
        var updated = await WalletsTestFixture.ServiceWrapper.SaveSpendingCustomization(new() { Profile = changed, Metadata = CreateMetadata() });
        updated.IsSuccess.Should().BeTrue(updated.Message);
        updated.Response!.Budgets.Single().WalletIds.Should().Equal(wallet.Id);
        updated.Response.Preferences.HideAmounts.Should().BeTrue();
    }

    [TestCase(1000)]
    [TestCase(20)]
    public async Task Record_Backdates_RetriesOnce_AndAnnotationsNeverRepostMoney(int startingBalance)
    {
        var owner = await SeedCredential();
        var other = await SeedCredential();
        var wallet = await SeedWallet(owner.Id, startingBalance);
        await using (var setup = CreateDbContext())
        {
            var currency = new CurrencyType { Id = Guid.NewGuid(), TenantId = WalletsTestFixture.TestTenantId, Name = "US Dollar", CurrencyIsoCode3 = "USD", IsEnabled = true };
            setup.Add(currency);
            var type = await setup.Set<WalletType>().AsTracking().SingleAsync(x => x.Id == WalletsTestFixture.TestWalletTypeId);
            type.CurrencyTypeId = currency.Id;
            await setup.SaveChangesAsync();
        }
        var date = DateTime.UtcNow.Date.AddMonths(-1).AddDays(-1);
        Guid entryId;
        using (WalletsTestFixture.PushActor(owner.Id))
        {
            var category = SpendingCustomization.CreateDefault().Categories.First(x => x.Kind == "Expense");
            var command = new RecordSpendingEntryRequest { WalletId = wallet.Id, Kind = "Expense", Amount = 12.34m, CategoryId = category.Id,
                Category = category.Name, EffectiveAt = date, Note = "Lunch", IdempotencyKey = Guid.NewGuid().ToString(), Metadata = CreateMetadata() };
            var first = await WalletsTestFixture.ServiceWrapper.RecordSpendingEntry(command);
            first.IsSuccess.Should().BeTrue(first.Message);
            var retry = await WalletsTestFixture.ServiceWrapper.RecordSpendingEntry(command);
            retry.IsSuccess.Should().BeTrue(retry.Message);
            retry.Response!.EntryId.Should().Be(first.Response!.EntryId);
            entryId = first.Response.EntryId;
            var changed = await WalletsTestFixture.ServiceWrapper.RecordSpendingEntry(command with { Note = "Changed intent" });
            changed.HttpStatusCode.Should().Be(HttpStatusCode.Conflict);
            var month = new DateTime(date.Year, date.Month, 1, 0, 0, 0, DateTimeKind.Utc);
            var list = await WalletsTestFixture.ServiceWrapper.WalletSpendingActivity(new() { From = month, To = month.AddMonths(1), Metadata = CreateMetadata() });
            list.Response!.Items.Should().ContainSingle(x => x.Id == entryId && x.EffectiveAt == date && x.Note == "Lunch");
            var annotation = first.Response with { Note = "Business lunch", EffectiveAt = DateTime.UtcNow.Date };
            var edit = await WalletsTestFixture.ServiceWrapper.AnnotateSpendingEntry(new() { Annotation = annotation, Metadata = CreateMetadata() });
            edit.IsSuccess.Should().BeTrue(edit.Message);
            (await WalletsTestFixture.ServiceWrapper.AnnotateSpendingEntry(new() { Annotation = annotation, Metadata = CreateMetadata() })).HttpStatusCode.Should().Be(HttpStatusCode.Conflict);
            var oldMonth = await WalletsTestFixture.ServiceWrapper.WalletSpendingActivity(new() { From = month, To = month.AddMonths(1), Metadata = CreateMetadata() });
            oldMonth.Response!.Items.Should().BeEmpty();
            await using var db = CreateDbContext();
            (await db.Set<Wallet>().SingleAsync(x => x.Id == wallet.Id)).Balance.Should().Be(startingBalance - command.Amount);
        }
        using (WalletsTestFixture.PushActor(other.Id))
        {
            var forbidden = await WalletsTestFixture.ServiceWrapper.AnnotateSpendingEntry(new()
            { Metadata = CreateMetadata(), Annotation = new() { EntryId = entryId, Version = 2, Note = "Not mine", EffectiveAt = DateTime.UtcNow } });
            forbidden.HttpStatusCode.Should().Be(HttpStatusCode.NotFound);
        }
    }

    [Test]
    public async Task Http_Customization_RequiresCapability()
    {
        HttpClient.DefaultRequestHeaders.Add("X-Wallets-Test-No-Role", "true");
        HttpClient.DefaultRequestHeaders.Add("X-Wallets-Test-Capabilities", "unrelated:view");
        var response = await HttpClient.PostAsJsonAsync("/api/wallets/spending/customization/get", new GetSpendingCustomizationRequest { Metadata = CreateMetadata() });
        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }
}
