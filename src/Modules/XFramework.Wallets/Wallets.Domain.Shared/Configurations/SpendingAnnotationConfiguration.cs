using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Wallets.Domain.Shared.Contracts;

namespace Wallets.Domain.Shared.Configurations;

public sealed class SpendingAnnotationConfiguration : IEntityTypeConfiguration<SpendingAnnotation>
{
    public void Configure(EntityTypeBuilder<SpendingAnnotation> entity)
    {
        entity.ToTable("SpendingAnnotation", "Wallet");
        entity.HasKey(x => new { x.TenantId, x.OwnerId, x.EntryId });
        entity.Property(x => x.Note).HasMaxLength(200);
        entity.Property(x => x.LabelIds).HasColumnType("uuid[]");
        entity.Property(x => x.Version).IsConcurrencyToken();
        entity.HasIndex(x => new { x.TenantId, x.OwnerId, x.EffectiveAt });
        entity.HasOne<WalletLedgerEntry>().WithMany().HasForeignKey(x => x.EntryId).OnDelete(DeleteBehavior.Restrict);
    }
}
