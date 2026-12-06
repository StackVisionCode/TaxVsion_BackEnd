using BuildingBlocks.Platform.OperatorAudit;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaxVision.Auth.Domain.TenantDomains;

namespace TaxVision.Auth.Infrastructure.Persistence.Configurations;

public sealed class ReservedSubdomainEntryConfiguration : IEntityTypeConfiguration<ReservedSubdomainEntry>
{
    public void Configure(EntityTypeBuilder<ReservedSubdomainEntry> builder)
    {
        builder.ToTable("ReservedSubdomainEntries");
        builder.HasKey(entry => entry.Id);
        builder.Property(entry => entry.Id).ValueGeneratedNever();
        builder.Property(entry => entry.Slug).HasMaxLength(63).IsRequired();
        builder.Property(entry => entry.Skeleton).HasMaxLength(63).IsRequired();
        builder.Property(entry => entry.Reason).HasMaxLength(PlatformReason.MaxLength).IsRequired();

        // Un nombre por esqueleto: "tax0ffice" y "taxoffice" son el mismo.
        builder.HasIndex(entry => entry.Skeleton).IsUnique();
    }
}
