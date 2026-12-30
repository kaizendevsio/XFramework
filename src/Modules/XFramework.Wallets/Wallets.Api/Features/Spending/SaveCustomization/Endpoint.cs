using Spending.Contracts;
using Wallets.Api.Features.Spending.Shared;
using XFramework.Core.Patterns;
using XFramework.Integration.Attributes;

namespace Wallets.Api.Features.Spending.SaveCustomization;

public static class SaveCustomizationEndpoint
{
    [BoltHandler(TenantAccessMode = TenantAccessMode.ActorTenant, RequiredActorCapabilities = [WalletAuthorizationCapabilities.Update])]
    [MapPost("/api/wallets/spending/customization/save", Tags = ["Spending"], RequireAuthorization = true,
        TenantAccessMode = TenantAccessMode.ActorTenant, RequiredActorCapabilities = [WalletAuthorizationCapabilities.Update])]
    public static Task<Result<SpendingCustomization>> Handle(SaveSpendingCustomizationRequest request, SpendingCustomizationService service, CancellationToken ct)
        => service.SaveAsync(request, ct);
}
