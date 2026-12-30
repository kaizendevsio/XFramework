using Spending.Contracts;

namespace Wallets.Domain.Shared.Contracts.Requests;

[MemoryPackable]
public partial record GetSpendingCustomizationRequest : RequestBase,
    IBoltRequest<GetSpendingCustomizationRequest, CmdResponse<SpendingCustomization>>;

[MemoryPackable]
public partial record SaveSpendingCustomizationRequest : RequestBase,
    IBoltRequest<SaveSpendingCustomizationRequest, CmdResponse<SpendingCustomization>>
{
    public SpendingCustomization Profile { get; init; } = new();
}

[MemoryPackable]
public partial record AnnotateSpendingEntryRequest : RequestBase,
    IBoltRequest<AnnotateSpendingEntryRequest, CmdResponse<SpendingEntryAnnotation>>
{
    public SpendingEntryAnnotation Annotation { get; init; } = new();
}
