using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaxVision.CloudStorage.Domain.Providers;

namespace TaxVision.CloudStorage.Infrastructure.Persistence.Configurations;

/// <summary>Apps de la plataforma en Google Drive, OneDrive y Dropbox. No son de una oficina.</summary>
public sealed class DriveProviderAppConfiguration : IEntityTypeConfiguration<DriveProviderApp>
{
    public void Configure(EntityTypeBuilder<DriveProviderApp> builder)
    {
        builder.ToTable("DriveProviderApps");
        builder.HasKey(app => app.Id);
        builder.Property(app => app.Provider).HasMaxLength(32).IsRequired();
        builder.Property(app => app.ClientId).HasMaxLength(200).IsRequired();
        builder.Property(app => app.ProtectedClientSecret).HasMaxLength(2048).IsRequired();
        builder.Property(app => app.SecretHint).HasMaxLength(4).IsRequired();
        builder.Property(app => app.Status).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(app => app.RowVersion).IsRowVersion();

        builder.HasIndex(app => new { app.Provider, app.ClientId }).IsUnique();
        // Una sola vigente por proveedor.
        builder
            .HasIndex(app => new { app.Provider, app.Status })
            .IsUnique()
            .HasFilter("[Status] = 'Current'")
            .HasDatabaseName("UX_DriveProviderApps_Current");
    }
}
