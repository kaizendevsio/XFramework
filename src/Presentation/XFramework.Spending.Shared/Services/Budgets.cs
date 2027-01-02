using System.Globalization;
using Spending.Contracts;
using XFramework.Spending.Core;

namespace XFramework.Spending.Shared.Services;

public enum BudgetPhase { Upcoming, Active, Ended }

public enum BudgetHealth { Fine, Close, Over }

/// <summary>
/// A budget's actual spending. <paramref name="Complete"/> is false until every month the budget covers has loaded,
/// and the UI says so rather than showing a partial total as final.
/// </summary>
public sealed record BudgetProgress(SpendingBudget Budget, decimal Spent, IReadOnlyList<SpendingEntry> Entries, bool Complete,
    BudgetPhase Phase, double Elapsed)
{
    public decimal Left => Budget.Amount - Spent;
    public double Used => Budget.Amount <= 0 ? 0 : (double)(Spent / Budget.Amount);
    public BudgetHealth Health => Used > 1 ? BudgetHealth.Over : Used >= 0.85 ? BudgetHealth.Close : BudgetHealth.Fine;
}

/// <summary>Budget actuals from entries: expenses only, in the budget's currency, dated in [From, To), matching its filters.</summary>
public static class Budgets
{
    /// <summary>UTC months a budget touches (only up to the current month: entries are never dated in the future).</summary>
    public static IReadOnlyList<DateTime> Months(SpendingBudget budget, DateTime currentMonth)
    {
        var list = new List<DateTime>();
        for (var m = new DateTime(budget.From.Year, budget.From.Month, 1, 0, 0, 0, DateTimeKind.Utc); m < budget.To && m <= currentMonth; m = m.AddMonths(1))
            list.Add(m);
        return list;
    }

    public static bool Matches(SpendingState state, SpendingBudget budget, SpendingEntry entry)
    {
        if (entry.Kind != EntryKind.Expense || entry.Currency != budget.Currency) return false;
        var at = entry.Date.UtcDateTime;
        if (at < budget.From || at >= budget.To) return false;
        if (budget.WalletIds.Count > 0 && !budget.WalletIds.Contains(entry.WalletId)) return false;
        if (budget.CategoryIds.Count > 0 && (state.CategoryOf(entry)?.Id is not { } id || !budget.CategoryIds.Contains(id))) return false;
        if (budget.LabelIds.Count > 0 && !entry.LabelIds.Any(budget.LabelIds.Contains)) return false;
        return true;
    }

    public static BudgetProgress Progress(SpendingState state, SpendingBudget budget)
    {
        var entries = new List<SpendingEntry>();
        var complete = true;
        foreach (var month in Months(budget, state.CurrentMonth))
        {
            if (state.EntriesIn(month) is { } list) entries.AddRange(list.Where(e => Matches(state, budget, e)));
            else complete = false;
        }
        var now = state.Now.UtcDateTime;
        var phase = now < budget.From ? BudgetPhase.Upcoming : now >= budget.To ? BudgetPhase.Ended : BudgetPhase.Active;
        var elapsed = phase switch
        {
            BudgetPhase.Upcoming => 0,
            BudgetPhase.Ended => 1,
            _ => (now - budget.From).TotalSeconds / Math.Max(1, (budget.To - budget.From).TotalSeconds)
        };
        return new BudgetProgress(budget, entries.Sum(e => e.Amount), entries.OrderByDescending(e => e.Date).ToList(), complete, phase, elapsed);
    }

    /// <summary>"1 – 30 Nov 2026" (the end shown inclusive, as people read it; stored exclusive).</summary>
    public static string Period(SpendingBudget budget)
    {
        var last = budget.To.AddDays(-1);
        var c = CultureInfo.InvariantCulture;
        if (budget.From == FirstOfMonth(budget.From) && budget.To == budget.From.AddMonths(1)) return budget.From.ToString("MMMM yyyy", c);
        if (budget.From.Year != last.Year) return $"{budget.From.ToString("d MMM yyyy", c)} – {last.ToString("d MMM yyyy", c)}";
        if (budget.From.Month != last.Month) return $"{budget.From.ToString("d MMM", c)} – {last.ToString("d MMM yyyy", c)}";
        return $"{budget.From.Day} – {last.ToString("d MMM yyyy", c)}";
    }

    /// <summary>The next period of the same shape: the next calendar month for a month budget, otherwise the same number of days.</summary>
    public static (DateTime From, DateTime To) NextPeriod(SpendingBudget budget)
    {
        if (budget.From == FirstOfMonth(budget.From) && budget.To == FirstOfMonth(budget.To))
        {
            var months = (budget.To.Year - budget.From.Year) * 12 + budget.To.Month - budget.From.Month;
            return (budget.To, budget.To.AddMonths(months));
        }
        return (budget.To, budget.To + (budget.To - budget.From));
    }

    public static DateTime FirstOfMonth(DateTime value) => new(value.Year, value.Month, 1, 0, 0, 0, DateTimeKind.Utc);
}
