namespace Wallets.Domain.Shared.Contracts;

/// <summary>User annotations reference immutable ledger entries; audit dates remain unchanged.</summary>
public sealed class SpendingAnnotation : IHasTenantId
{
    public Guid TenantId { get; set; }
    public Guid OwnerId { get; set; }
    public Guid EntryId { get; set; }
    public int Version { get; set; }
    public Guid? CategoryId { get; set; }
    public Guid[] LabelIds { get; set; } = [];
    public string Note { get; set; } = "";
    public DateTime EffectiveAt { get; set; }
    public DateTime ModifiedAt { get; set; }
}
