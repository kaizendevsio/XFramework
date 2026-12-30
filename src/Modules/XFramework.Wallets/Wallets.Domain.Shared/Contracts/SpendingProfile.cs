namespace Wallets.Domain.Shared.Contracts;

/// <summary>Bounded owner settings. Contains no balances or ledger mutations.</summary>
public sealed class SpendingProfile : IHasTenantId
{
    public Guid TenantId { get; set; }
    public Guid OwnerId { get; set; }
    public int Version { get; set; }
    public string Document { get; set; } = "{}";
    public DateTime ModifiedAt { get; set; }
}
