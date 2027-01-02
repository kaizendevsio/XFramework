namespace Wallets.Domain.Shared.Contracts.Responses;

[MemoryPackable]
public partial record WalletSpendingActivityResponse
{
    public List<WalletSpendingActivityLine> Items { get; init; } = [];
    public bool HasMore { get; init; }
}

[MemoryPackable]
public partial record WalletSpendingActivityLine
{
    public Guid Id { get; init; }
    public Guid OperationId { get; init; }
    public Guid WalletId { get; init; }
    public DateTime CreatedAt { get; init; }
    public int OperationType { get; init; }
    public decimal Amount { get; init; }
    public string? Note { get; init; }
    public DateTime? EffectiveAt { get; init; }
    public Guid? CategoryId { get; init; }
    public List<Guid> LabelIds { get; init; } = [];
    public int AnnotationVersion { get; init; }
    /// <summary>Receipt photos linked to this entry (owner-scoped). Files stay private in Storage.</summary>
    public List<Spending.Contracts.SpendingPhoto> Photos { get; init; } = [];
}
