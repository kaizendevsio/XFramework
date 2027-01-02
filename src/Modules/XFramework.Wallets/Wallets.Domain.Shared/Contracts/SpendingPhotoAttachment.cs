namespace Wallets.Domain.Shared.Contracts;

/// <summary>
/// Links a private Storage file (a receipt photo) to an owner's ledger entry. Metadata only: the ledger entry, its
/// amount and the wallet balance are never touched by attaching or removing a photo.
/// </summary>
public sealed class SpendingPhotoAttachment : IHasTenantId
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid OwnerId { get; set; }
    public Guid EntryId { get; set; }
    public Guid StorageFileId { get; set; }
    public string ContentType { get; set; } = "";
    public long SizeBytes { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public DateTime CreatedAt { get; set; }
}
