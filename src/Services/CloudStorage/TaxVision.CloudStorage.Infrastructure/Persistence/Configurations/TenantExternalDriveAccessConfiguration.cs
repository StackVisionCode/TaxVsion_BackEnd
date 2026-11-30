using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaxVision.CloudStorage.Domain.Providers;

namespace TaxVision.CloudStorage.Infrastructure.Persistence.Configurations;

/// <summary>Proyección del derecho a External Drive: una fila por oficina (Id = TenantId).</summary>
public sealed class TenantExternalDriveAccessConfiguration : IEntityTypeConfiguration<TenantExternalDriveAccess>
{
    public void Configure(EntityTypeBuilder<TenantExternalDriveAccess> builder)
    {
        builder.ToTable("TenantExternalDriveAccess");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.TenantId).IsRequired();
        builder.Property(x => x.Entitled).IsRequired();
        builder.Property(x => x.DenialReason).HasConversion<string>().HasMaxLength(32);
        builder.Property(x => x.RevisionNumber).IsRequired();
        builder.Property(x => x.UpdatedAtUtc).IsRequired();
        builder.HasIndex(x => x.TenantId).IsUnique();
    }
}
