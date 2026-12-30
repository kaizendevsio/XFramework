using Storage.Domain.Shared.Contracts.Responses;

namespace Storage.Domain.Shared.Contracts.Requests;

/// <summary>
/// Stores one receipt photo for a Spending entry. Only the Wallets service may call this, on behalf of the signed-in
/// owner it has already checked. Storage binds the file to that actor, the entry and the receipt purpose, keeps it
/// private, and validates the image structure itself.
/// </summary>
[MemoryPackable]
public partial record UploadSpendingReceiptFileRequest : RequestBase,
    ICommand<QueryResponse<StorageFileResponse>>,
    IBoltRequest<UploadSpendingReceiptFileRequest, QueryResponse<StorageFileResponse>>
{
    public Guid EntryId { get; set; }
    public byte[] Bytes { get; set; } = [];
}

/// <summary>Short-lived signed URL for a receipt photo owned by the calling actor and bound to the entry. Wallets only.</summary>
[MemoryPackable]
public partial record GetSpendingReceiptDownloadUrlRequest : RequestBase,
    ICommand<QueryResponse<StorageDownloadUrlResponse>>,
    IBoltRequest<GetSpendingReceiptDownloadUrlRequest, QueryResponse<StorageDownloadUrlResponse>>
{
    public Guid EntryId { get; set; }
    public Guid StorageFileId { get; set; }
}

/// <summary>Soft-deletes a receipt photo owned by the calling actor and bound to the entry. Wallets only.</summary>
[MemoryPackable]
public partial record DeleteSpendingReceiptFileRequest : RequestBase,
    ICommand<CmdResponse>,
    IBoltRequest<DeleteSpendingReceiptFileRequest, CmdResponse>
{
    public Guid EntryId { get; set; }
    public Guid StorageFileId { get; set; }
}

/// <summary>
/// Claims a receipt photo once Wallets has linked it to the entry. Receipt uploads are created with a claim deadline,
/// so a file whose link never lands (failure, cancellation, an uncertain response) is removed by Storage maintenance.
/// Wallets only; the file must be the actor's own and bound to the entry.
/// </summary>
[MemoryPackable]
public partial record ClaimSpendingReceiptFileRequest : RequestBase,
    ICommand<QueryResponse<StorageFileResponse>>,
    IBoltRequest<ClaimSpendingReceiptFileRequest, QueryResponse<StorageFileResponse>>
{
    public Guid EntryId { get; set; }
    public Guid StorageFileId { get; set; }
}
