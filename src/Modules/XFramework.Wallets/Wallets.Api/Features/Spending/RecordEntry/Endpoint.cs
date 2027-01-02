using Spending.Contracts;
using Wallets.Api.Features.Spending.Shared;
using XFramework.Core.Patterns;
using XFramework.Integration.Attributes;

namespace Wallets.Api.Features.Spending.RecordEntry;

public static class RecordSpendingEntryEndpoint
{
    [BoltHandler(TenantAccessMode = TenantAccessMode.ActorTenant, RequiredActorCapabilities = [WalletAuthorizationCapabilities.Update])]
    [MapPost("/api/wallets/spending/entries/record", Tags = ["Spending"], RequireAuthorization = true,
        TenantAccessMode = TenantAccessMode.ActorTenant, RequiredActorCapabilities = [WalletAuthorizationCapabilities.Update])]
    public static Task<Result<SpendingEntryAnnotation>> Handle(RecordSpendingEntryRequest request, SpendingCustomizationService service, CancellationToken ct)
        => service.RecordAsync(request, ct);
}
