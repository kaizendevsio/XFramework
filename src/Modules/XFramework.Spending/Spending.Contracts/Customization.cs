using MemoryPack;

namespace Spending.Contracts;

// Personal presentation and reporting data only. Wallets remains the balance authority.
[MemoryPackable]
public partial record SpendingCustomization
{
    public int Version { get; init; }
    public List<SpendingCategory> Categories { get; init; } = [];
    public List<SpendingLabel> Labels { get; init; } = [];
    public List<WalletPresentation> Wallets { get; init; } = [];
    public List<SpendingBudget> Budgets { get; init; } = [];
    public SpendingPreferences Preferences { get; init; } = new();

    public static SpendingCustomization CreateDefault()
    {
        string[] expense = ["Food & drink", "Groceries", "Transport", "Shopping", "Home", "Health", "Entertainment", "Travel", "Other"];
        string[] income = ["Salary", "Freelance", "Gift", "Other income"];
        string[] icons = ["Utensils", "ShoppingBasket", "Bus", "ShoppingBag", "House", "Heart", "Clapperboard", "Plane", "Circle", "BriefcaseBusiness", "Laptop", "Gift", "Circle"];
        string[] colors = ["#f97316", "#22c55e", "#3b82f6", "#a855f7", "#14b8a6", "#ef4444", "#ec4899", "#06b6d4", "#64748b"];
        return new() { Categories = expense.Concat(income).Select((name, i) => new SpendingCategory
        {
            Id = Guid.Parse($"5350454e-4449-4e47-8000-{i + 1:000000000000}"), Name = name,
            LegacyName = name, Kind = i < expense.Length ? "Expense" : "Income", Icon = icons[i], Color = colors[i % colors.Length], Order = i
        }).ToList() };
    }
}

[MemoryPackable]
public partial record SpendingCategory
{
    public Guid Id { get; init; }
    public string Name { get; init; } = "";
    public string Kind { get; init; } = "Expense";
    public string Color { get; init; } = "#64748b";
    public string Icon { get; init; } = "Circle";
    public int Order { get; init; }
    public bool Archived { get; init; }
    public string? LegacyName { get; init; }
}

[MemoryPackable]
public partial record SpendingLabel
{
    public Guid Id { get; init; }
    public string Name { get; init; } = "";
    public string Color { get; init; } = "#64748b";
    public bool Archived { get; init; }
}

[MemoryPackable]
public partial record WalletPresentation
{
    public Guid WalletId { get; init; }
    public string Name { get; init; } = "";
    public string Color { get; init; } = "#22c55e";
    public string Icon { get; init; } = "Wallet";
    public int Order { get; init; }
    public bool Hidden { get; init; }
    public bool ExcludeFromOverview { get; init; }
}

[MemoryPackable]
public partial record SpendingPreferences
{
    public string MainCurrency { get; init; } = "USD";
    public Guid? DefaultWalletId { get; init; }
    public bool HideAmounts { get; init; }
    public string NumberFormat { get; init; } = "en-US";
    public int MonthStartDay { get; init; } = 1;
}

[MemoryPackable]
public partial record SpendingBudget
{
    public Guid Id { get; init; }
    public string Name { get; init; } = "";
    public string Currency { get; init; } = "USD";
    public decimal Amount { get; init; }
    // Explicit UTC date boundaries: start inclusive, end exclusive. Repeat by creating the next period.
    public DateTime From { get; init; }
    public DateTime To { get; init; }
    public List<Guid> WalletIds { get; init; } = [];
    public List<Guid> CategoryIds { get; init; } = [];
    public List<Guid> LabelIds { get; init; } = [];
    public bool Archived { get; init; }
}

[MemoryPackable]
public partial record SpendingEntryAnnotation
{
    public Guid EntryId { get; init; }
    public int Version { get; init; }
    public Guid? CategoryId { get; init; }
    public List<Guid> LabelIds { get; init; } = [];
    public string Note { get; init; } = "";
    public DateTime EffectiveAt { get; init; }
}
