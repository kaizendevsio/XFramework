using Spending.Contracts;
using Wallets.Api.Features.Spending.Shared;
using XFramework.Core.Patterns;
using XFramework.Integration.Attributes;

namespace Wallets.Api.Features.Spending.AnnotateEntry;

public static class AnnotateEntryEndpoint
{
    [BoltHandler(TenantAccessMode = TenantAccessMode.ActorTenant, RequiredActorCapabilities = [WalletAuthorizationCapabilities.Update])]
    [MapPost("/api/wallets/spending/entries/annotate", Tags = ["Spending"], RequireAuthorization = true,
        TenantAccessMode = TenantAccessMode.ActorTenant, RequiredActorCapabilities = [WalletAuthorizationCapabilities.Update])]
    public static Task<Result<SpendingEntryAnnotation>> Handle(AnnotateSpendingEntryRequest request, SpendingCustomizationService service, CancellationToken ct)
        => service.AnnotateAsync(request, ct);
}
