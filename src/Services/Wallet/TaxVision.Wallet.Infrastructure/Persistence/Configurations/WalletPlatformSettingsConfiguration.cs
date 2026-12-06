using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaxVision.Wallet.Domain.Platform;

namespace TaxVision.Wallet.Infrastructure.Persistence.Configurations;

// Fila única de la plataforma (sin tenant); la migración siembra WalletPlatformSettings.Defaults().
public sealed class WalletPlatformSettingsConfiguration : IEntityTypeConfiguration<WalletPlatformSettings>
{
    public void Configure(EntityTypeBuilder<WalletPlatformSettings> builder)
    {
        builder.ToTable("WalletPlatformSettings");
        builder.HasKey(settings => settings.Id);
        builder.Property(settings => settings.Id).ValueGeneratedNever();
        builder.Property(settings => settings.MaxAdjustmentMicros).IsRequired();
        builder.Property(settings => settings.UpdatedByUserId).IsRequired();
        builder.Property(settings => settings.UpdatedAtUtc).IsRequired();
        builder.HasData(WalletPlatformSettings.Defaults());
    }
}
