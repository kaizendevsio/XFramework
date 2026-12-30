using Spending.Contracts;

namespace Wallets.Domain.Shared.Contracts.Requests;

[MemoryPackable]
public partial record RecordSpendingEntryRequest : RequestBase,
    IBoltRequest<RecordSpendingEntryRequest, CmdResponse<SpendingEntryAnnotation>>
{
    public Guid WalletId { get; init; }
    public string Kind { get; init; } = "Expense";
    public decimal Amount { get; init; }
    public Guid? CategoryId { get; init; }
    public string Category { get; init; } = "Other";
    public List<Guid> LabelIds { get; init; } = [];
    public string Note { get; init; } = "";
    public DateTime? EffectiveAt { get; init; }
    public string IdempotencyKey { get; init; } = "";
}
