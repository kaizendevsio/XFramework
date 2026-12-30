using System.Globalization;
using XFramework.Spending.Core;

namespace XFramework.Spending.Shared.Services;

/// <summary>
/// One category's total. Grouped by the stable <paramref name="CategoryId"/> (names can repeat: an active category may
/// share its name with an archived one); <paramref name="Key"/> identifies the group for charts and legends.
/// </summary>
public sealed record CategoryShare(string Key, Guid? CategoryId, string Category, decimal Amount, double Share, int Count);

/// <summary>One bar group in the daily chart. Values are per currency; currencies are never mixed.</summary>
public sealed record DailyFlow(string Day, decimal Income, decimal Spent);

public sealed record WalletMonth(decimal In, decimal Out, int Count);

public sealed record CategoryLook(string Icon, string Background, string Foreground);

/// <summary>Pure calculations behind the dashboard. Transfers and adjustments never count as income or spending.</summary>
public static class SpendingInsights
{
    /// <summary>Home figures: only wallets that count in the overview (not hidden, not excluded).</summary>
    public static SpendingSummary Summary(SpendingState state, string currency)
        => SpendingSummary.Calculate(state.OverviewWallets, state.OverviewActivity, currency);

    // ── Number format ──────────────────────────────────────────────────────────────────────────
    // Built by hand rather than from CultureInfo so it works with invariant globalization (WebAssembly)
    // and changes only grouping and decimal marks; the currency symbol always leads.
    private static NumberFormatInfo _numbers = NumberFormatInfo.InvariantInfo;

    public static NumberFormatInfo Numbers => _numbers;

    /// <summary>Applies the saved number format (one of <see cref="CustomizationRules.NumberFormats"/>); anything else uses 1,234.56.</summary>
    public static void UseNumberFormat(string? culture)
    {
        var (group, dec) = culture switch
        {
            "de-DE" => (".", ","),
            "fr-FR" => ("\u202F", ","),
            _ => (",", ".")
        };
        var info = (NumberFormatInfo)NumberFormatInfo.InvariantInfo.Clone();
        info.NumberGroupSeparator = group;
        info.NumberDecimalSeparator = dec;
        _numbers = NumberFormatInfo.ReadOnly(info);
    }

    /// <summary>Expenses (or income) of one currency by category, largest first, with each one's share of the total.</summary>
    public static IReadOnlyList<CategoryShare> SpendingByCategory(IEnumerable<SpendingEntry> entries, string currency, EntryKind kind = EntryKind.Expense)
    {
        var expenses = entries.Where(x => x.Currency == currency && x.Kind == kind).ToList();
        var total = expenses.Sum(x => x.Amount);
        if (total <= 0) return [];
        return expenses.GroupBy(x => x.CategoryId is { } id ? id.ToString("N") : "name:" + x.Category)
            .Select(g =>
            {
                var first = g.OrderByDescending(x => x.Date).First();
                var amount = g.Sum(x => x.Amount);
                return new CategoryShare(g.Key, first.CategoryId, first.Category, amount, (double)(amount / total), g.Count());
            })
            .OrderByDescending(x => x.Amount).ThenBy(x => x.Category, StringComparer.Ordinal).ThenBy(x => x.Key, StringComparer.Ordinal).ToList();
    }

    public static IReadOnlyList<DailyFlow> Daily(IEnumerable<SpendingEntry> entries, string currency, DateTime month, DateTimeOffset now)
    {
        var days = DateTime.DaysInMonth(month.Year, month.Month);
        if (month.Year == now.UtcDateTime.Year && month.Month == now.UtcDateTime.Month) days = now.UtcDateTime.Day;
        var byDay = entries.Where(x => x.Currency == currency && x.Kind is EntryKind.Income or EntryKind.Expense)
            .GroupBy(x => x.Date.UtcDateTime.Day).ToDictionary(g => g.Key, g => g.ToList());
        return Enumerable.Range(1, days).Select(day =>
        {
            var list = byDay.GetValueOrDefault(day) ?? [];
            return new DailyFlow(day.ToString(CultureInfo.InvariantCulture),
                list.Where(x => x.Kind == EntryKind.Income).Sum(x => x.Amount),
                list.Where(x => x.Kind == EntryKind.Expense).Sum(x => x.Amount));
        }).ToList();
    }

    public static WalletMonth ForWallet(IEnumerable<SpendingEntry> entries, Guid walletId)
    {
        var list = entries.Where(x => x.WalletId == walletId).ToList();
        return new WalletMonth(
            list.Where(x => x.Kind == EntryKind.Income).Sum(x => x.Amount),
            list.Where(x => x.Kind == EntryKind.Expense).Sum(x => x.Amount),
            list.Count);
    }

    /// <summary>Average daily spending over the elapsed days of the month.</summary>
    public static decimal DailyAverage(decimal spent, DateTime month, DateTimeOffset now)
    {
        var days = month.Year == now.UtcDateTime.Year && month.Month == now.UtcDateTime.Month
            ? now.UtcDateTime.Day : DateTime.DaysInMonth(month.Year, month.Month);
        return days <= 0 ? 0 : spent / days;
    }

    /// <summary>Whole-number percentage without the invariant culture's "50 %" spacing; shows "<1%" for small non-zero shares.</summary>
    public static string Percent(double share)
    {
        var value = share * 100;
        if (value > 0 && value < 1) return "<1%";
        return Math.Round(value, MidpointRounding.AwayFromZero).ToString("0", CultureInfo.InvariantCulture) + "%";
    }

    public static string MonthLabel(DateTime month) => month.ToString("MMMM yyyy", CultureInfo.InvariantCulture);

    public static string KindLabel(EntryKind kind) => kind switch
    {
        EntryKind.Income => "Income",
        EntryKind.Expense => "Expense",
        EntryKind.Transfer => "Transfer",
        _ => "Adjustment"
    };

    private static readonly Dictionary<string, string> Symbols = new(StringComparer.Ordinal)
    {
        ["USD"] = "$", ["EUR"] = "€", ["GBP"] = "£", ["JPY"] = "¥", ["PHP"] = "₱", ["KRW"] = "₩",
        ["INR"] = "₹", ["AUD"] = "A$", ["CAD"] = "C$", ["SGD"] = "S$", ["NZD"] = "NZ$", ["HKD"] = "HK$"
    };

    public static string Symbol(string currency) => Symbols.TryGetValue(currency, out var s) ? s : currency + " ";

    /// <summary>Display money with the currency symbol and the currency's precision (via <see cref="SpendingMoney"/>).</summary>
    public static string Money(decimal amount, string currency)
        => (amount < 0 ? "−" : "") + Symbol(currency)
           + Math.Abs(amount).ToString("N" + SpendingMoney.Precision(currency), _numbers);

    /// <summary>Signed display amount. Transfer direction is not part of the activity contract, so transfers are unsigned.</summary>
    public static string SignedAmount(SpendingEntry entry) => entry.Kind switch
    {
        EntryKind.Income => "+" + Money(Math.Abs(entry.Amount), entry.Currency),
        EntryKind.Expense => "−" + Money(Math.Abs(entry.Amount), entry.Currency),
        _ => Money(Math.Abs(entry.Amount), entry.Currency)
    };

    public static string SignedMoney(decimal amount, string currency)
        => (amount > 0 ? "+" : "") + Money(amount, currency);

    /// <summary>Icon and soft colour pair for a category badge, matching the approved mobile mock.</summary>
    public static CategoryLook CategoryStyle(string category, EntryKind kind) => kind switch
    {
        EntryKind.Transfer => new("arrow-right-left", "#E5E9EF", "#475670"),
        EntryKind.Adjustment => new("rotate-ccw", "#ECEDE9", "#56605A"),
        _ => category switch
        {
            "Food & drink" => new("utensils", "#FCEAD8", "#A94F14"),
            "Groceries" => new("shopping-basket", "#E2F0DD", "#3A7A2A"),
            "Transport" => new("bus", "#DCE9F9", "#2459A0"),
            "Shopping" => new("shopping-bag", "#F5E0EC", "#953672"),
            "Home" => new("house", "#EEE5D6", "#755425"),
            "Health" => new("heart-pulse", "#FAE0E0", "#AE3535"),
            "Entertainment" => new("clapperboard", "#E7E2F7", "#5640A3"),
            "Travel" => new("plane", "#DBF1F1", "#1A7377"),
            "Salary" => new("briefcase", "#DCF2E6", "#0B7A52"),
            "Freelance" => new("laptop", "#DCF2E6", "#0B7A52"),
            "Gift" => new("gift", "#DCF2E6", "#0B7A52"),
            "Other income" => new("coins", "#DCF2E6", "#0B7A52"),
            _ => kind == EntryKind.Income ? new("coins", "#DCF2E6", "#0B7A52") : new("ellipsis", "#ECEDE9", "#56605A")
        }
    };

    public static string WalletIcon(string name)
    {
        var n = name.ToLowerInvariant();
        if (n.Contains("saving")) return "piggy-bank";
        if (n.Contains("cash")) return "banknote";
        if (n.Contains("travel") || n.Contains("trip")) return "plane";
        if (n.Contains("bank") || n.Contains("checking")) return "landmark";
        return "wallet";
    }

    /// <summary>Card colour slot (1-5) for a wallet, by its position in the list.</summary>
    public static int WalletTone(int index) => index % 5 + 1;

    /// <summary>Splits a formatted amount into whole and fractional parts so cents can be set smaller.</summary>
    public static (string Whole, string Fraction) SplitAmount(decimal amount, string currency)
    {
        var text = Money(amount, currency);
        if (SpendingMoney.Precision(currency) == 0) return (text, string.Empty);
        var dot = text.LastIndexOf(_numbers.NumberDecimalSeparator, StringComparison.Ordinal);
        return dot < 0 ? (text, string.Empty) : (text[..dot], text[dot..]);
    }

    /// <summary>Stable palette slot (1-9) per category so a category keeps its colour across views. Each expense category has its own slot.</summary>
    public static int CategoryTone(string category)
    {
        var index = Array.IndexOf(SpendingCategories.Expenses, category);
        if (index < 0) index = Array.IndexOf(SpendingCategories.Income, category);
        if (index < 0) index = Math.Abs(StableHash(category));
        return index % 9 + 1;
    }

    private static int StableHash(string value)
    {
        unchecked
        {
            var hash = 17;
            foreach (var c in value) hash = hash * 31 + c;
            return hash == int.MinValue ? 0 : hash;
        }
    }
}

/// <summary>
/// Holds the idempotency key for one form. Retrying the same command reuses the key so the backend can
/// de-duplicate; changing any field or completing successfully issues a new key.
/// </summary>
public sealed class IdempotencyKey
{
    private string? _fingerprint;
    private string _key = NewKey();

    public string For(string fingerprint)
    {
        if (!string.Equals(_fingerprint, fingerprint, StringComparison.Ordinal))
        {
            _fingerprint = fingerprint;
            _key = NewKey();
        }
        return _key;
    }

    public void Reset()
    {
        _fingerprint = null;
        _key = NewKey();
    }

    private static string NewKey() => "spending-" + Guid.NewGuid().ToString("N");
}
