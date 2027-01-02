using XFramework.Spending.Shared;
using Microsoft.Extensions.Logging;
using System.Text.Json;
using XFramework.Spending.Core;

namespace XFramework.Spending.Maui;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        var builder = MauiApp.CreateBuilder().UseMauiApp<App>();
        builder.Services.AddMauiBlazorWebView();
        using var settings = typeof(MauiProgram).Assembly.GetManifestResourceStream("SpendingSettings.json")!;
        using var json = JsonDocument.Parse(settings);
        var options = json.RootElement.GetProperty("Spending").Deserialize<SpendingOptions>()!;
#if DEBUG && WINDOWS
        // Windows debug uses the same local, user-authenticated API host as the web client.
        using var development = typeof(MauiProgram).Assembly.GetManifestResourceStream("SpendingDevelopmentSettings.json")!;
        using var developmentJson = JsonDocument.Parse(development);
        options = developmentJson.RootElement.GetProperty("Spending").Deserialize<SpendingOptions>()!;
        options.IdentityApi = new Uri(new Uri("http://localhost:5207/"), options.IdentityApi).AbsoluteUri;
        options.WalletsApi = new Uri(new Uri("http://localhost:5207/"), options.WalletsApi).AbsoluteUri;
#endif
        builder.Services.AddSingleton(options);
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton(new HttpClient { Timeout = TimeSpan.FromSeconds(30) });
        builder.Services.AddScoped<ISessionStore, SecureSessionStore>();
        builder.Services.AddScoped<SpendingApiClient>();
        builder.Services.AddSpendingUi();
#if DEBUG
        builder.Services.AddBlazorWebViewDeveloperTools();
        builder.Logging.AddDebug();
#endif
        return builder.Build();
    }
}
