using Spending.Contracts;

namespace Wallets.Domain.Shared.Contracts.Requests;

/// <summary>
/// Attaches a receipt photo (JPEG, PNG or WebP, up to 10 MB) to one of the caller's own entries. Browsers use the
/// binary REST route <c>POST /api/wallets/spending/entries/{entryId}/photos</c>; this request is the Bolt path.
/// </summary>
[MemoryPackable]
public partial record AttachSpendingPhotoRequest : RequestBase,
    IBoltRequest<AttachSpendingPhotoRequest, CmdResponse<SpendingPhoto>>
{
    public Guid EntryId { get; init; }
    public byte[] Bytes { get; init; } = [];
}

/// <summary>Removes one of the caller's receipt photos from their entry.</summary>
[MemoryPackable]
public partial record RemoveSpendingPhotoRequest : RequestBase,
    IBoltRequest<RemoveSpendingPhotoRequest, CmdResponse>
{
    public Guid EntryId { get; init; }
    public Guid PhotoId { get; init; }
}

/// <summary>A short-lived signed URL to view one of the caller's receipt photos.</summary>
[MemoryPackable]
public partial record GetSpendingPhotoUrlRequest : RequestBase,
    IBoltRequest<GetSpendingPhotoUrlRequest, CmdResponse<SpendingPhotoUrl>>
{
    public Guid EntryId { get; init; }
    public Guid PhotoId { get; init; }
}
