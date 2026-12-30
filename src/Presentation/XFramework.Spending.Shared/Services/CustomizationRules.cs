using System.Text.RegularExpressions;
using Spending.Contracts;
using XFramework.Spending.Core;

namespace XFramework.Spending.Shared.Services;

/// <summary>
/// The rules a saved customization profile must follow, as agreed with the backend. The forms check them first so a
/// person sees the problem before anything is sent. Wallet and budget rules apply only to what a save adds or changes:
/// data already stored (written by another client, or referring to a wallet that has since gone) never blocks an
/// unrelated save; the backend stays the authority.
/// </summary>
public static partial class CustomizationRules
{
    public const int MaxCategories = 200, MaxLabels = 200, MaxWallets = 200, MaxBudgets = 100, MaxNameLength = 40, MaxBudgetDays = 366;

    /// <summary>The backend accepts at most this many labels on one entry.</summary>
    public const int MaxLabelsPerEntry = 20;

    /// <summary>Number formats the backend accepts, with a sample of each.</summary>
    public static readonly IReadOnlyList<(string Culture, string Sample)> NumberFormats =
        [("en-US", "1,234.56"), ("en-GB", "1,234.56 (UK)"), ("de-DE", "1.234,56"), ("fr-FR", "1 234,56"), ("ja-JP", "1,234.56 (JP)")];

    [GeneratedRegex("^#[0-9a-fA-F]{6}$")]
    private static partial Regex HexColor();

    [GeneratedRegex("^[A-Za-z0-9]{1,40}$")]
    private static partial Regex IconName();

    /// <summary>A trimmed display name, or a readable error.</summary>
    public static string Name(string? value, string what)
    {
        var name = (value ?? string.Empty).Trim();
        if (name.Length == 0) throw new SpendingException($"Give the {what} a name.");
        if (name.Length > MaxNameLength) throw new SpendingException($"Keep the {what} name under {MaxNameLength + 1} characters.");
        if (name.Contains('|')) throw new SpendingException($"The {what} name can't contain “|”.");
        return name;
    }

    public static void Validate(SpendingCustomization previous, SpendingCustomization next, IReadOnlyList<SpendingWallet> wallets)
    {
        if (next.Categories.Count > MaxCategories || next.Labels.Count > MaxLabels || next.Wallets.Count > MaxWallets || next.Budgets.Count > MaxBudgets)
            throw new SpendingException("You've reached the limit for categories, labels, wallets or budgets. Archive some first.");
        Unique(next.Categories.Select(x => x.Id), "category");
        Unique(next.Labels.Select(x => x.Id), "label");
        Unique(next.Wallets.Select(x => x.WalletId), "wallet");
        Unique(next.Budgets.Select(x => x.Id), "budget");

        foreach (var old in previous.Categories)
        {
            var now = next.Categories.FirstOrDefault(x => x.Id == old.Id)
                ?? throw new SpendingException($"“{old.Name}” can be archived but not removed, because entries may use it.");
            if (now.Kind != old.Kind || now.LegacyName != old.LegacyName)
                throw new SpendingException($"“{old.Name}” can't change between income and expense.");
        }
        foreach (var old in previous.Labels)
            if (next.Labels.All(x => x.Id != old.Id)) throw new SpendingException($"“{old.Name}” can be archived but not removed, because entries may use it.");

        foreach (var c in next.Categories)
        {
            Name(c.Name, "category");
            if (c.Kind is not ("Expense" or "Income")) throw new SpendingException("A category is either for expenses or for income.");
            Look(c.Color, c.Icon);
        }
        foreach (var group in next.Categories.Where(x => !x.Archived).GroupBy(x => (x.Kind, x.Name.Trim().ToUpperInvariant())))
            if (group.Count() > 1) throw new SpendingException($"There's already a category called “{group.First().Name}”.");
        foreach (var l in next.Labels)
        {
            Name(l.Name, "label");
            Look(l.Color, "Tag");
        }
        foreach (var group in next.Labels.Where(x => !x.Archived).GroupBy(x => x.Name.Trim().ToUpperInvariant()))
            if (group.Count() > 1) throw new SpendingException($"There's already a label called “{group.First().Name}”.");

        var own = wallets.ToDictionary(x => x.Id);
        foreach (var w in next.Wallets.Where(w => !previous.Wallets.Any(old => SameWallet(old, w))))
        {
            if (!own.ContainsKey(w.WalletId)) throw new SpendingException("That wallet is no longer available. Refresh and try again.");
            Name(w.Name, "wallet");
            Look(w.Color, w.Icon);
        }

        var prefs = next.Preferences;
        if (prefs.DefaultWalletId is { } wallet && wallet != previous.Preferences.DefaultWalletId && !own.ContainsKey(wallet))
            throw new SpendingException("Choose one of your wallets as the default.");
        if (NumberFormats.All(x => x.Culture != prefs.NumberFormat)) throw new SpendingException("Choose one of the listed number formats.");
        if (prefs.MonthStartDay is < 1 or > 28) throw new SpendingException("The month can start on day 1 to 28.");
        if (prefs.MainCurrency is not { Length: 3 }) throw new SpendingException("Choose a main currency.");

        var expense = next.Categories.Where(x => x.Kind == "Expense").Select(x => x.Id).ToHashSet();
        var labels = next.Labels.Select(x => x.Id).ToHashSet();
        foreach (var b in next.Budgets.Where(b => !previous.Budgets.Any(old => SameBudget(old, b)))) Budget(b, own, expense, labels);
    }

    private static bool SameWallet(WalletPresentation a, WalletPresentation b) =>
        a.WalletId == b.WalletId && a.Name == b.Name && a.Color == b.Color && a.Icon == b.Icon && a.Order == b.Order
        && a.Hidden == b.Hidden && a.ExcludeFromOverview == b.ExcludeFromOverview;

    private static bool SameBudget(SpendingBudget a, SpendingBudget b) =>
        a.Id == b.Id && a.Name == b.Name && a.Currency == b.Currency && a.Amount == b.Amount && a.From == b.From && a.To == b.To
        && a.Archived == b.Archived && a.WalletIds.SequenceEqual(b.WalletIds) && a.CategoryIds.SequenceEqual(b.CategoryIds)
        && a.LabelIds.SequenceEqual(b.LabelIds);

    public static void Budget(SpendingBudget b, IReadOnlyDictionary<Guid, SpendingWallet> wallets, IReadOnlySet<Guid> expenseCategories, IReadOnlySet<Guid> labels)
    {
        Name(b.Name, "budget");
        if (b.Currency is not { Length: 3 }) throw new SpendingException("Choose the budget's currency.");
        SpendingMoney.Validate(b.Amount, b.Currency);
        if (b.From.TimeOfDay != TimeSpan.Zero || b.To.TimeOfDay != TimeSpan.Zero || b.To <= b.From)
            throw new SpendingException("The budget must end after it starts.");
        if ((b.To - b.From).TotalDays > MaxBudgetDays) throw new SpendingException($"A budget can cover up to {MaxBudgetDays} days.");
        foreach (var id in b.WalletIds)
            if (!wallets.TryGetValue(id, out var w) || w.Currency != b.Currency)
                throw new SpendingException($"Only {b.Currency} wallets can count toward this budget.");
        if (b.CategoryIds.Any(id => !expenseCategories.Contains(id))) throw new SpendingException("Choose expense categories for the budget.");
        if (b.LabelIds.Any(id => !labels.Contains(id))) throw new SpendingException("One of the budget's labels no longer exists.");
    }

    private static void Look(string color, string icon)
    {
        if (!HexColor().IsMatch(color ?? string.Empty)) throw new SpendingException("Choose a colour from the list.");
        if (!IconName().IsMatch(icon ?? string.Empty)) throw new SpendingException("Choose an icon from the list.");
    }

    private static void Unique(IEnumerable<Guid> ids, string what)
    {
        var seen = new HashSet<Guid>();
        foreach (var id in ids)
            if (id == Guid.Empty || !seen.Add(id)) throw new SpendingException($"A {what} is listed twice. Reload and try again.");
    }
}
