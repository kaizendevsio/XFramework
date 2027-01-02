using System.Text.Json;
using XFramework.Spending.Core;

namespace XFramework.Spending.Maui;

public sealed class SecureSessionStore : ISessionStore
{
    private const string Key = "spending.session";
    public async Task<SpendingSession?> ReadAsync()
    {
        try
        {
            var json = await SecureStorage.Default.GetAsync(Key);
            return json is null ? null : JsonSerializer.Deserialize<SpendingSession>(json);
        }
        catch (Exception ex) when (ex is JsonException or System.Security.Cryptography.CryptographicException)
        {
            SecureStorage.Default.Remove(Key);
            return null;
        }
    }

    public async Task WriteAsync(SpendingSession? session)
    {
        if (session is null) SecureStorage.Default.Remove(Key);
        else await SecureStorage.Default.SetAsync(Key, JsonSerializer.Serialize(session));
    }
}
