using Wallets.Domain.Shared.Contracts.Responses;
using XFramework.Core.Patterns;
using XFramework.Integration.Attributes;

namespace Wallets.Api.Features.Wallets.SpendingActivity;

public static class GetWalletSpendingActivityEndpoint
{
    [BoltHandler(TenantAccessMode = TenantAccessMode.ActorTenant,
        RequiredActorCapabilities = [WalletAuthorizationCapabilities.View])]
    [MapPost("/api/wallets/spending/activity", Tags = ["Wallets"],
        Summary = "Read the signed-in owner's spending activity", RequireAuthorization = true,
        TenantAccessMode = TenantAccessMode.ActorTenant,
        RequiredActorCapabilities = [WalletAuthorizationCapabilities.View])]
    public static Task<Result<WalletSpendingActivityResponse>> Handle(
        WalletSpendingActivityRequest request, SpendingActivityService service, CancellationToken ct) =>
        service.GetAsync(request, ct);
}
