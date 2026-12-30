using System.Globalization;
using System.Text;
using XFramework.Spending.Core;

namespace XFramework.Spending.Shared.Services;

/// <summary>
/// CSV of activity rows (RFC 4180). Every field is quoted, and a field that a spreadsheet could run as a formula
/// (starting with =, +, -, @, tab or carriage return) is prefixed with an apostrophe so it stays text.
/// Amounts are unsigned with the currency's precision and a "." decimal point; the Type column gives the direction.
/// </summary>
public static class CsvExport
{
    public static readonly string[] Header = ["Date (UTC)", "Type", "Amount", "Currency", "Category", "Labels", "Wallet", "Note"];

    public static string Build(IEnumerable<SpendingEntry> entries, Func<Guid, string> walletName, Func<Guid, string> labelName)
    {
        var text = new StringBuilder();
        Line(text, Header);
        foreach (var e in entries.OrderBy(x => x.Date))
        {
            Line(text,
            [
                e.Date.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                SpendingInsights.KindLabel(e.Kind),
                e.Amount.ToString("F" + SpendingMoney.Precision(e.Currency), CultureInfo.InvariantCulture),
                e.Currency,
                e.Category,
                string.Join("; ", e.LabelIds.Select(labelName)),
                walletName(e.WalletId),
                e.Note
            ]);
        }
        return text.ToString();
    }

    public static string Field(string? value)
    {
        var v = value ?? string.Empty;
        if (v.Length > 0 && v[0] is '=' or '+' or '-' or '@' or '\t' or '\r') v = "'" + v;
        return "\"" + v.Replace("\"", "\"\"") + "\"";
    }

    private static void Line(StringBuilder text, IReadOnlyList<string> fields)
    {
        for (var i = 0; i < fields.Count; i++)
        {
            if (i > 0) text.Append(',');
            text.Append(Field(fields[i]));
        }
        text.Append("\r\n");
    }
}
