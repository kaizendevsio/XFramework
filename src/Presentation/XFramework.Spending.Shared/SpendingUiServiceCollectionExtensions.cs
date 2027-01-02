using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using XFramework.Spending.Shared.Services;

namespace XFramework.Spending.Shared;

public static class SpendingUiServiceCollectionExtensions
{
    /// <summary>
    /// Registers the shared Spending UI (the scoped <see cref="SpendingState"/>). The UI is self-contained:
    /// it needs no component library, only <c>_content/XFramework.Spending.Shared/spending.css</c>.
    /// The host must also register <c>SpendingApiClient</c> (with its HttpClient), <c>SpendingOptions</c>,
    /// <c>ISessionStore</c> and <c>TimeProvider</c>.
    /// </summary>
    public static IServiceCollection AddSpendingUi(this IServiceCollection services)
    {
        services.TryAddScoped<SpendingState>();
        services.TryAddScoped<PhotoInterop>();
        return services;
    }

    /// <summary>Kept for source compatibility with earlier hosts. The UI no longer uses BlazorBlueprint components.</summary>
    [Obsolete("The Spending UI no longer uses BlazorBlueprint components; call AddSpendingUi() instead.")]
    public static IServiceCollection AddSpendingUi(this IServiceCollection services, bool registerBlueprint)
        => services.AddSpendingUi();
}
