using System.Globalization;
using XFramework.Spending.Core;

namespace XFramework.Spending.Shared.Services;

/// <summary>
/// Keypad-driven amount entry. The buffer is the digits typed so far ("", "18", "18.5"); it never holds
/// more decimals than the currency allows, and the integer part is capped well under the backend maximum.
/// </summary>
public static class AmountInput
{
    public const string Delete = "del";
    public const string Point = ".";

    public static string Press(string buffer, string key, string currency)
    {
        var decimals = SpendingMoney.Precision(currency);
        if (key == Delete) return buffer.Length == 0 ? buffer : buffer[..^1];
        if (key == Point) return decimals == 0 || buffer.Contains('.') ? buffer : (buffer.Length == 0 ? "0" : buffer) + ".";
        if (key.Length != 1 || !char.IsAsciiDigit(key[0])) return buffer;
        var dot = buffer.IndexOf('.');
        if (dot >= 0) return buffer.Length - dot - 1 >= decimals ? buffer : buffer + key;
        if (buffer == "0") return key;
        return buffer.Length >= 9 ? buffer : buffer + key;
    }

    public static decimal Value(string buffer)
        => decimal.TryParse(buffer.TrimEnd('.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value) ? value : 0m;

    /// <summary>Re-fits a buffer to a different currency's precision (e.g. after switching wallet).</summary>
    public static string Fit(string buffer, string currency)
    {
        var decimals = SpendingMoney.Precision(currency);
        var dot = buffer.IndexOf('.');
        if (dot < 0) return buffer;
        return decimals == 0 ? buffer[..dot] : buffer[..Math.Min(buffer.Length, dot + 1 + decimals)];
    }

    /// <summary>Display text for the big amount: grouped integer part, decimals exactly as typed.</summary>
    public static string Display(string buffer)
    {
        if (buffer.Length == 0) return "0";
        var dot = buffer.IndexOf('.');
        var whole = dot < 0 ? buffer : buffer[..dot];
        var grouped = long.TryParse(whole.Length == 0 ? "0" : whole, out var n) ? n.ToString("N0", CultureInfo.InvariantCulture) : whole;
        return dot < 0 ? grouped : grouped + buffer[dot..];
    }
}
