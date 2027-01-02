using System.Globalization;
using XFramework.Spending.Core;

namespace XFramework.Spending.Shared.Services;

/// <summary>One series in a column chart. <paramref name="Color"/> is any CSS colour, usually a chart token.</summary>
public sealed record ChartSeries(string Name, string Color);

/// <summary>One x position: a short axis label, a long label for the readout, and one value per series.</summary>
public sealed record ChartPoint(string Label, string LongLabel, IReadOnlyList<decimal> Values);

/// <summary>One donut segment. A folded segment (several small categories together) has no single category to open.</summary>
public sealed record DonutSlice(string Key, string Name, decimal Amount, double Share, string Color, bool Openable, int Count);

/// <summary>Income and spending for one UTC month in one currency. <paramref name="Partial"/> marks the month in progress.</summary>
public sealed record MonthFlow(DateTime Month, decimal Income, decimal Spent, int Count, bool Partial)
{
    public decimal Net => Income - Spent;
}

/// <summary>Chart geometry and data shaping. Pure functions; currencies are never mixed.</summary>
public static class Charts
{
    /// <summary>Neutral colour for the folded "smaller categories" segment and for categories without a colour.</summary>
    public const string Neutral = "var(--sp-cat-0)";
    public const string IncomeColor = "var(--sp-flow-in)";
    public const string SpendingColor = "var(--sp-flow-out)";

    // Fixed category → palette slot, matched to the hue of each category's badge. The order never depends on rank,
    // so a category keeps its colour whatever else is on screen.
    private static readonly Dictionary<string, int> Slots = new(StringComparer.Ordinal)
    {
        ["Transport"] = 1, ["Food & drink"] = 2, ["Travel"] = 3, ["Home"] = 4,
        ["Shopping"] = 5, ["Groceries"] = 6, ["Entertainment"] = 7, ["Health"] = 8
    };

    public static string CategoryColor(string category)
        => Slots.TryGetValue(category, out var slot) ? $"var(--sp-cat-{slot})" : Neutral;

    /// <summary>The colours offered for categories, labels and wallets: the validated chart palette (light steps).</summary>
    public static readonly IReadOnlyList<(string Hex, string Name)> Palette =
    [
        ("#2a78d6", "Blue"), ("#eb6834", "Orange"), ("#1baf7a", "Aqua"), ("#eda100", "Yellow"),
        ("#e87ba4", "Pink"), ("#008300", "Green"), ("#6250d6", "Violet"), ("#e34948", "Red"), ("#898781", "Grey")
    ];

    private static readonly Dictionary<string, int> PaletteSlots = new(StringComparer.OrdinalIgnoreCase)
    {
        ["#2a78d6"] = 1, ["#eb6834"] = 2, ["#1baf7a"] = 3, ["#eda100"] = 4,
        ["#e87ba4"] = 5, ["#008300"] = 6, ["#6250d6"] = 7, ["#e34948"] = 8, ["#898781"] = 0
    };

    /// <summary>
    /// A saved colour as CSS: palette colours become their chart token (which has its own dark-mode step);
    /// any other saved hex is used as is, so an entity always keeps the colour its owner chose.
    /// </summary>
    public static string ColorOf(string? hex)
        => hex is null ? Neutral : PaletteSlots.TryGetValue(hex, out var slot) ? $"var(--sp-cat-{slot})" : hex;

    /// <summary>A category's saved colour: by id first, then by name for its kind, then the built-in slots.</summary>
    public static string CategoryColor(SpendingState state, Guid? id, string name, EntryKind kind)
        => (id is { } known ? state.FindCategory(known) : null) is { } c ? ColorOf(c.Color)
            : state.CategoryNamed(name, kind) is { } n ? ColorOf(n.Color) : CategoryColor(name);

    /// <summary>Colour lookup for category totals of one kind (see <see cref="CategoryColor(SpendingState, Guid?, string, EntryKind)"/>).</summary>
    public static Func<CategoryShare, string> CategoryColors(SpendingState state, EntryKind kind = EntryKind.Expense)
        => share => CategoryColor(state, share.CategoryId, share.Category, kind);

    /// <summary>The built-in catch-all categories ("Other", "Other income"), recognised by their stable legacy name.</summary>
    public static Func<CategoryShare, bool> IsCatchAll(SpendingState state)
        => share => ((share.CategoryId is { } id ? state.FindCategory(id)?.LegacyName : null) ?? share.Category) is "Other" or "Other income";

    /// <summary>Monthly income and spending for the given months, oldest first. Months not loaded yet are skipped.</summary>
    public static IReadOnlyList<MonthFlow> Monthly(SpendingState state, string currency, IReadOnlyList<DateTime> months,
        Func<SpendingEntry, bool>? filter = null)
    {
        var list = new List<MonthFlow>();
        foreach (var month in months)
        {
            if (state.EntriesIn(month) is not { } entries) continue;
            var own = entries.Where(x => x.Currency == currency && x.Kind is EntryKind.Income or EntryKind.Expense
                && state.CountsInOverview(x.WalletId) && (filter?.Invoke(x) ?? true)).ToList();
            list.Add(new MonthFlow(month,
                own.Where(x => x.Kind == EntryKind.Income).Sum(x => x.Amount),
                own.Where(x => x.Kind == EntryKind.Expense).Sum(x => x.Amount),
                own.Count, month == state.CurrentMonth));
        }
        return list;
    }

    /// <summary>
    /// Donut segments for a month's spending, at most <paramref name="max"/>. With more categories than that, the
    /// largest named ones keep their own segment and the rest (including "Other") fold into one neutral segment.
    /// </summary>
    public static IReadOnlyList<DonutSlice> CategorySlices(IReadOnlyList<CategoryShare> shares, Func<CategoryShare, string> colorOf,
        Func<CategoryShare, bool>? isCatchAll = null, int max = 6)
    {
        if (shares.Count <= max)
            return shares.Select(c => new DonutSlice(c.Key, c.Category, c.Amount, c.Share, colorOf(c), true, c.Count)).ToList();
        var catchAll = isCatchAll ?? (c => c.Category is "Other" or "Other income");
        var own = shares.Where(c => !catchAll(c)).Take(max - 1).ToList();
        var rest = shares.Except(own).ToList();
        var slices = own.Select(c => new DonutSlice(c.Key, c.Category, c.Amount, c.Share, colorOf(c), true, c.Count)).ToList();
        slices.Add(new DonutSlice(RestKey, $"{rest.Count} smaller categories", rest.Sum(x => x.Amount), rest.Sum(x => x.Share), Neutral, false, rest.Sum(x => x.Count)));
        return slices;
    }

    public const string RestKey = "__rest";

    /// <summary>The colour a legend row shows: its own segment's colour, or the folded segment's.</summary>
    public static string LegendColor(IReadOnlyList<DonutSlice> slices, string key)
        => slices.FirstOrDefault(x => x.Key == key)?.Color ?? Neutral;

    /// <summary>Round axis maximum and step for <paramref name="ticks"/> intervals (1, 2, 2.5 or 5 × 10ⁿ).</summary>
    public static (decimal Top, decimal Step) NiceScale(decimal max, int ticks = 3)
    {
        if (max <= 0) return (ticks, 1);
        var raw = (double)max / ticks;
        var magnitude = Math.Pow(10, Math.Floor(Math.Log10(raw)));
        var normal = raw / magnitude;
        var nice = normal <= 1 ? 1 : normal <= 2 ? 2 : normal <= 2.5 ? 2.5 : normal <= 5 ? 5 : 10;
        var step = (decimal)(nice * magnitude);
        if (step <= 0) step = 1;
        return (step * Math.Ceiling(max / step), step);
    }

    /// <summary>Compact axis label: in full under 10,000 (1,500), then K and M (12K, 1.2M), with the currency symbol.</summary>
    public static string Compact(decimal value, string currency)
    {
        var symbol = SpendingInsights.Symbol(currency);
        var abs = Math.Abs(value);
        var text = abs switch
        {
            >= 1_000_000m => (abs / 1_000_000m).ToString("0.#", SpendingInsights.Numbers) + "M",
            >= 10_000m => (abs / 1_000m).ToString("0.#", SpendingInsights.Numbers) + "K",
            _ => abs.ToString("#,0.##", SpendingInsights.Numbers)
        };
        return (value < 0 ? "−" : "") + symbol + text;
    }

    /// <summary>A column with 4px rounded top corners and a square base, as an SVG path.</summary>
    public static string ColumnPath(double x, double y, double width, double height)
    {
        var r = Math.Min(4, Math.Min(height, width / 2));
        return FormattableString.Invariant(
            $"M{x:0.##},{y + height:0.##}V{y + r:0.##}Q{x:0.##},{y:0.##} {x + r:0.##},{y:0.##}H{x + width - r:0.##}Q{x + width:0.##},{y:0.##} {x + width:0.##},{y + r:0.##}V{y + height:0.##}Z");
    }

    /// <summary>An annular sector from <paramref name="start"/> to <paramref name="end"/> (radians, 0 = 12 o'clock, clockwise).</summary>
    public static string SectorPath(double cx, double cy, double outer, double inner, double start, double end)
    {
        var large = end - start > Math.PI ? 1 : 0;
        (double X, double Y) P(double r, double a) => (cx + r * Math.Sin(a), cy - r * Math.Cos(a));
        var (x0, y0) = P(outer, start);
        var (x1, y1) = P(outer, end);
        var (x2, y2) = P(inner, end);
        var (x3, y3) = P(inner, start);
        return FormattableString.Invariant(
            $"M{x0:0.###},{y0:0.###}A{outer:0.###},{outer:0.###} 0 {large} 1 {x1:0.###},{y1:0.###}L{x2:0.###},{y2:0.###}A{inner:0.###},{inner:0.###} 0 {large} 0 {x3:0.###},{y3:0.###}Z");
    }

    /// <summary>
    /// An SVG &lt;text&gt; element (Razor reserves the text tag). The content is HTML-encoded, so names from the
    /// backend are always shown as text.
    /// </summary>
    public static Microsoft.AspNetCore.Components.MarkupString SvgText(string cssClass, double x, double y, string anchor, string content)
        => new($"<text class=\"{cssClass}\" x=\"{N(x)}\" y=\"{N(y)}\" text-anchor=\"{anchor}\">{System.Net.WebUtility.HtmlEncode(content)}</text>");

    public static string N(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);

    public static string ShortMonth(DateTime month) => month.ToString("MMM", CultureInfo.InvariantCulture);
}
