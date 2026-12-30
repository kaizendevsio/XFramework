using System.Globalization;

namespace XFramework.Spending.Core;

public sealed class SpendingOptions
{
    public Guid TenantId { get; set; } = Guid.Parse("6f5517d5-b920-432e-a46f-5fb1dd1a978c");
    public Guid RoleId { get; set; }
    public string IdentityApi { get; set; } = "http://xeon-dev:8261/";
    public string WalletsApi { get; set; } = "http://xeon-dev:9696/";
    public bool AllowInsecureDevelopmentHttp { get; set; }
    public bool IsConfigured => TenantId != Guid.Empty && RoleId != Guid.Empty;

    public Uri Endpoint(string root, string path)
    {
        var uri = new Uri(new Uri(root.TrimEnd('/') + "/", UriKind.Absolute), path);
        if (uri.Scheme != "https" && !(AllowInsecureDevelopmentHttp && uri.Scheme == "http"))
            throw new SpendingException("A secure backend connection must be configured.");
        return uri;
    }
}

public sealed record SpendingSession(string AccessToken, string RefreshToken, Guid SessionId,
    Guid CredentialId, Guid TenantId, string DisplayName, DateTimeOffset ExpiresAt);
public interface ISessionStore
{
    Task<SpendingSession?> ReadAsync();
    Task WriteAsync(SpendingSession? session);
}
public sealed class MemorySessionStore : ISessionStore
{
    private SpendingSession? _session;
    public Task<SpendingSession?> ReadAsync() => Task.FromResult(_session);
    public Task WriteAsync(SpendingSession? session) { _session = session; return Task.CompletedTask; }
}

public sealed record WalletOption(Guid Id, string Name, Guid CurrencyId, string Currency);
public sealed record SpendingWallet(Guid Id, Guid WalletTypeId, string Name, string Currency,
    Guid CurrencyId, decimal Balance, decimal AvailableBalance);
public enum EntryKind { Expense, Income, Transfer, Adjustment }
public sealed record SpendingEntry(Guid Id, Guid OperationId, Guid WalletId, DateTimeOffset Date,
    EntryKind Kind, decimal Amount, string Currency, string Category, string Note)
{
    public Guid? CategoryId { get; init; }
    public List<Guid> LabelIds { get; init; } = [];
    public int AnnotationVersion { get; init; }
    /// <summary>Receipt photos (metadata only; the files stay private in Storage).</summary>
    public List<global::Spending.Contracts.SpendingPhoto> Photos { get; init; } = [];
}
public sealed record EntryCommand(Guid WalletId, EntryKind Kind, decimal Amount, string Category, string Note, string Key)
{
    public Guid? CategoryId { get; init; }
    public List<Guid> LabelIds { get; init; } = [];
    public DateTime? EffectiveAt { get; init; }
}
public sealed record TransferCommand(Guid SourceWalletId, Guid TargetWalletId, decimal Amount, string Key);
public sealed class SpendingException(string message) : Exception(message);

public static class SpendingMoney
{
    public static int Precision(string currency) => currency switch { "JPY" or "KRW" => 0, "KWD" or "BHD" or "JOD" or "OMR" or "TND" => 3, _ => 2 };
    public static string Format(decimal amount, string currency) => $"{currency} {amount.ToString($"N{Precision(currency)}", CultureInfo.InvariantCulture)}";
    public static void Validate(decimal amount, string currency)
    {
        if (amount <= 0 || amount > 1_000_000_000m || decimal.Round(amount, Precision(currency)) != amount)
            throw new SpendingException($"Enter a positive amount with up to {Precision(currency)} decimal places.");
    }
}

public static class SpendingCategories
{
    public static readonly string[] Expenses = ["Food & drink", "Groceries", "Transport", "Shopping", "Home", "Health", "Entertainment", "Travel", "Other"];
    public static readonly string[] Income = ["Salary", "Freelance", "Gift", "Other income"];
    public static string Encode(string category, string note) => $"Spending | {category} | {note.Trim()}";
    public static (string Category, string Note) Decode(string? text)
    {
        if (text?.StartsWith("SpendingV2 | ", StringComparison.Ordinal) == true)
        {
            try
            {
                using var json = System.Text.Json.JsonDocument.Parse(text[13..]);
                return (json.RootElement.GetProperty("category").GetString() ?? "Other", json.RootElement.GetProperty("note").GetString() ?? "");
            }
            catch (System.Text.Json.JsonException) { }
            catch (KeyNotFoundException) { }
        }
        var parts = text?.Split(" | ", 3);
        return parts is { Length: 3 } && parts[0] == "Spending"
            ? (parts[1], parts[2]) : ("Other", text ?? "Wallet activity");
    }
}

public sealed record SpendingSummary(decimal Balance, decimal Income, decimal Expenses)
{
    public decimal Net => Income - Expenses;
    public static SpendingSummary Calculate(IEnumerable<SpendingWallet> wallets, IEnumerable<SpendingEntry> entries, string currency) => new(
        wallets.Where(x => x.Currency == currency).Sum(x => x.Balance),
        entries.Where(x => x.Currency == currency && x.Kind == EntryKind.Income).Sum(x => x.Amount),
        entries.Where(x => x.Currency == currency && x.Kind == EntryKind.Expense).Sum(x => x.Amount));
}
