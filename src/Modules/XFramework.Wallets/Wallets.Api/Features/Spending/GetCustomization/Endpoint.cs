using Spending.Contracts;
using Wallets.Api.Features.Spending.Shared;
using XFramework.Core.Patterns;
using XFramework.Integration.Attributes;

namespace Wallets.Api.Features.Spending.GetCustomization;

public static class GetCustomizationEndpoint
{
    [BoltHandler(TenantAccessMode = TenantAccessMode.ActorTenant, RequiredActorCapabilities = [WalletAuthorizationCapabilities.View])]
    [MapPost("/api/wallets/spending/customization/get", Tags = ["Spending"], RequireAuthorization = true,
        TenantAccessMode = TenantAccessMode.ActorTenant, RequiredActorCapabilities = [WalletAuthorizationCapabilities.View])]
    public static Task<Result<SpendingCustomization>> Handle(GetSpendingCustomizationRequest request, SpendingCustomizationService service, CancellationToken ct)
        => service.GetAsync(request, ct);
}
