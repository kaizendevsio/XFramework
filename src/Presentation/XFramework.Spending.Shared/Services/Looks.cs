using System.Text;
using BlazorBlueprint.Icons.Lucide.Data;

namespace XFramework.Spending.Shared.Services;

/// <summary>Icons people can pick, and the mapping from saved (PascalCase) Lucide names to the icon component's names.</summary>
public static class Looks
{
    public static readonly IReadOnlyList<string> CategoryIcons =
    [
        "Utensils", "Coffee", "ShoppingBasket", "Bus", "Car", "Fuel", "TrainFront", "Plane", "ShoppingBag", "Shirt",
        "House", "Lightbulb", "Wifi", "Smartphone", "HeartPulse", "Pill", "Dumbbell", "Clapperboard", "Music", "Gamepad2",
        "BookOpen", "GraduationCap", "Baby", "Dog", "Gift", "BriefcaseBusiness", "Laptop", "Coins", "PiggyBank", "Landmark",
        "Receipt", "Wrench", "Scissors", "Ellipsis"
    ];

    public static readonly IReadOnlyList<string> WalletIcons =
        ["Wallet", "Banknote", "CreditCard", "PiggyBank", "Landmark", "Coins", "Plane", "House", "BriefcaseBusiness", "Gift"];

    private static readonly Dictionary<string, string> Cache = new(StringComparer.Ordinal);

    /// <summary>"ShoppingBasket" → "shopping-basket"; unknown names fall back to <paramref name="fallback"/>.</summary>
    public static string Icon(string? saved, string fallback = "circle")
    {
        if (string.IsNullOrWhiteSpace(saved)) return fallback;
        if (Cache.TryGetValue(saved, out var known)) return known;
        var text = new StringBuilder(saved.Length + 4);
        for (var i = 0; i < saved.Length; i++)
        {
            var c = saved[i];
            if (i > 0 && (char.IsUpper(c) || (char.IsDigit(c) && !char.IsDigit(saved[i - 1])))) text.Append('-');
            text.Append(char.ToLowerInvariant(c));
        }
        var name = text.ToString();
        var result = LucideIconData.IconExists(name) ? name : fallback;
        Cache[saved] = result;
        return result;
    }

    /// <summary>A readable name for an icon choice ("ShoppingBasket" → "Shopping basket").</summary>
    public static string IconLabel(string saved)
    {
        var kebab = Icon(saved, saved.ToLowerInvariant()).Replace('-', ' ');
        return kebab.Length == 0 ? saved : char.ToUpperInvariant(kebab[0]) + kebab[1..];
    }
}
