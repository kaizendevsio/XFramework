using FluentAssertions;
using NUnit.Framework;
using XFramework.Spending.Core;
using XFramework.Spending.Shared.Services;

namespace Spending.Tests;

public sealed class DemoWorkflowTests
{
    private static readonly TimeProvider Clock = new FixedClock();
    private static DemoSpendingBackend Backend() => new(Clock) { Latency = TimeSpan.Zero };

    [Test]
    public async Task ExpenseRetry_PostsOnce_AndRecordsCategoryAndNote()
    {
        var demo = Backend();
        var (wallets, _) = await demo.GetWalletsAsync();
        var wallet = wallets.First(x => x.Currency == "USD");
        var command = new EntryCommand(wallet.Id, EntryKind.Expense, 12.50m, "Food & drink", "Test coffee", "retry-key");
        await demo.RecordAsync(command, wallet);
        await demo.RecordAsync(command, wallet);
        var (updated, _) = await demo.GetWalletsAsync();
        updated.Single(x => x.Id == wallet.Id).Balance.Should().Be(wallet.Balance - 12.50m);
        var entries = await demo.GetActivityAsync(Clock.GetUtcNow().UtcDateTime, updated);
        entries.Count(x => x.Note == "Test coffee").Should().Be(1);
        entries.Single(x => x.Note == "Test coffee").Category.Should().Be("Food & drink");
    }

    [Test]
    public async Task Transfer_MovesBalancesWithoutChangingIncomeOrSpending()
    {
        var demo = Backend();
        var (wallets, _) = await demo.GetWalletsAsync();
        var source = wallets.First(x => x.Currency == "USD");
        var target = wallets.First(x => x.Currency == "USD" && x.Id != source.Id);
        var month = Clock.GetUtcNow().UtcDateTime;
        var before = SpendingSummary.Calculate(wallets, await demo.GetActivityAsync(month, wallets), "USD");
        await demo.TransferAsync(new(source.Id, target.Id, 25m, "transfer-key"), source, target);
        var (updated, _) = await demo.GetWalletsAsync();
        updated.Single(x => x.Id == source.Id).Balance.Should().Be(source.Balance - 25m);
        updated.Single(x => x.Id == target.Id).Balance.Should().Be(target.Balance + 25m);
        SpendingSummary.Calculate(updated, await demo.GetActivityAsync(month, updated), "USD").Should().Be(before);
    }

    [Test]
    public async Task Overdraft_DoesNotChangeBalanceOrActivity()
    {
        var demo = Backend();
        var (wallets, _) = await demo.GetWalletsAsync();
        var wallet = wallets.First();
        var month = Clock.GetUtcNow().UtcDateTime;
        var before = await demo.GetActivityAsync(month, wallets);
        await FluentActions.Awaiting(() => demo.RecordAsync(new(wallet.Id, EntryKind.Expense, wallet.Balance + 1, "Other", "Cannot spend", "overdraft"), wallet))
            .Should().ThrowAsync<SpendingException>();
        var (updated, _) = await demo.GetWalletsAsync();
        updated.Should().BeEquivalentTo(wallets);
        (await demo.GetActivityAsync(month, updated)).Should().BeEquivalentTo(before);
    }

    [Test]
    public async Task NewWallet_HasZeroBalance_AndASecondDemoDiscardsChanges()
    {
        var demo = Backend();
        var (wallets, options) = await demo.GetWalletsAsync();
        var available = options.First(x => wallets.All(w => w.WalletTypeId != x.Id));
        await demo.CreateWalletAsync(available.Id);
        var (updated, _) = await demo.GetWalletsAsync();
        updated.Single(x => x.WalletTypeId == available.Id).Balance.Should().Be(0);
        var (reset, _) = await Backend().GetWalletsAsync();
        reset.Should().HaveCount(wallets.Count);
        reset.Should().NotContain(x => x.WalletTypeId == available.Id);
    }

    [Test]
    public void RetryKey_ChangesWithPayloadAndResetsAfterSuccess()
    {
        var keys = new IdempotencyKey();
        var first = keys.For("wallet:expense:10");
        keys.For("wallet:expense:10").Should().Be(first);
        keys.For("wallet:expense:20").Should().NotBe(first);
        keys.Reset();
        keys.For("wallet:expense:10").Should().NotBe(first);
    }

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 11, 15, 12, 0, 0, TimeSpan.Zero);
    }
}
