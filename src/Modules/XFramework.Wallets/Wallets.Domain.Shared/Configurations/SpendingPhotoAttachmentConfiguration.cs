using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Wallets.Domain.Shared.Contracts;

namespace Wallets.Domain.Shared.Configurations;

public sealed class SpendingPhotoAttachmentConfiguration : IEntityTypeConfiguration<SpendingPhotoAttachment>
{
    public void Configure(EntityTypeBuilder<SpendingPhotoAttachment> entity)
    {
        entity.ToTable("SpendingPhotoAttachment", "Wallet");
        entity.HasKey(x => x.Id);
        entity.Property(x => x.ContentType).HasMaxLength(40);
        // Owner-scoped lookups by entry (activity lists, counts) and one link per Storage file.
        entity.HasIndex(x => new { x.TenantId, x.OwnerId, x.EntryId });
        entity.HasIndex(x => new { x.TenantId, x.StorageFileId }).IsUnique();
        entity.HasOne<WalletLedgerEntry>().WithMany().HasForeignKey(x => x.EntryId).OnDelete(DeleteBehavior.Restrict);
    }
}
