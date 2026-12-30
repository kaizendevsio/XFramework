using FluentAssertions;
using NUnit.Framework;
using Spending.Contracts;
using XFramework.Spending.Core;
using XFramework.Spending.Shared.Services;

namespace Spending.Tests;

public sealed class ReportingTests
{
    [Test]
    public async Task Budget_RequiresCurrencyKindPeriodAndEveryFilter()
    {
        var options = new SpendingOptions();
        using var http = new HttpClient();
        var clock = new FixedClock();
        var state = new SpendingState(new SpendingApiClient(http, options, new MemorySessionStore(), clock), options, clock);
        await state.StartDemoAsync();
        var category = state.CategoriesOf(EntryKind.Expense).First();
        var wallet = state.Wallets.First(w => w.Currency == "USD");
        var label = Guid.NewGuid();
        var start = new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc);
        var budget = new SpendingBudget { Currency = "USD", Amount = 100, From = start, To = start.AddMonths(1),
            WalletIds = [wallet.Id], CategoryIds = [category.Id], LabelIds = [label] };
        var entry = new SpendingEntry(Guid.NewGuid(), Guid.NewGuid(), wallet.Id, start,
            EntryKind.Expense, 10, "USD", category.Name, "") { CategoryId = category.Id, LabelIds = [label] };

        Budgets.Matches(state, budget, entry).Should().BeTrue();
        SpendingEntry[] excluded = [entry with { Currency = "EUR" }, entry with { Kind = EntryKind.Transfer },
            entry with { Kind = EntryKind.Income }, entry with { Date = start.AddTicks(-1) },
            entry with { Date = budget.To }, entry with { WalletId = Guid.NewGuid() },
            entry with { CategoryId = Guid.NewGuid(), Category = "Missing" }, entry with { LabelIds = [] }];
        excluded.Should().OnlyContain(e => !Budgets.Matches(state, budget, e));

        var spanning = budget with { From = start.AddMonths(-1) };
        Budgets.Progress(state, spanning).Complete.Should().BeFalse("unloaded history must not be presented as a final actual");
    }

    [Test]
    public void RepeatBudget_UsesCalendarMonthsAcrossLeapFebruary()
    {
        var january = new DateTime(2028, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        Budgets.NextPeriod(new SpendingBudget { From = january, To = january.AddMonths(1) })
            .Should().Be((january.AddMonths(1), january.AddMonths(2)));
    }

    [Test]
    public void Csv_PreservesQuotedMultilineNotesAndNeutralizesFormulas()
    {
        CsvExport.Field("=HYPERLINK(\"example\")").Should().Be("\"'=HYPERLINK(\"\"example\"\")\"");
        CsvExport.Field("Lunch, \"team\"\r\nNext line").Should().Be("\"Lunch, \"\"team\"\"\r\nNext line\"");
        CsvExport.Field("@SUM(A1)").Should().StartWith("\"'@");
    }

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 11, 15, 12, 0, 0, TimeSpan.Zero);
    }
}
