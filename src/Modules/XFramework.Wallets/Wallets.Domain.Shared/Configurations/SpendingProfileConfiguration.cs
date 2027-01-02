using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Wallets.Domain.Shared.Contracts;

namespace Wallets.Domain.Shared.Configurations;

public sealed class SpendingProfileConfiguration : IEntityTypeConfiguration<SpendingProfile>
{
    public void Configure(EntityTypeBuilder<SpendingProfile> entity)
    {
        entity.ToTable("SpendingProfile", "Wallet");
        entity.HasKey(x => new { x.TenantId, x.OwnerId });
        entity.Property(x => x.Document).HasColumnType("jsonb");
        entity.Property(x => x.Version).IsConcurrencyToken();
    }
}
