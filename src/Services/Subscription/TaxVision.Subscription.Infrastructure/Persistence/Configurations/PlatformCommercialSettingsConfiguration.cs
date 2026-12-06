using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaxVision.Subscription.Domain.Settings;

namespace TaxVision.Subscription.Infrastructure.Persistence.Configurations;

/// <summary>V2-F6-L17: la fila única de topes comerciales, sembrada por migración con 90 días y 20 %.</summary>
public sealed class PlatformCommercialSettingsConfiguration : IEntityTypeConfiguration<PlatformCommercialSettings>
{
    private static readonly DateTime SeededAtUtc = new(2026, 12, 4, 0, 0, 0, DateTimeKind.Utc);

    public void Configure(EntityTypeBuilder<PlatformCommercialSettings> builder)
    {
        builder.ToTable("PlatformCommercialSettings");
        builder.HasKey(settings => settings.Id);
        builder.Property(settings => settings.RowVersion).IsRowVersion();
        builder.Property(settings => settings.UpdatedAtUtc).IsRequired();
        builder.HasData(
            new
            {
                Id = PlatformCommercialSettings.PlatformId,
                MaxPeriodExtensionDays = PlatformCommercialSettings.DefaultMaxPeriodExtensionDays,
                SalesDiscountCapPercent = PlatformCommercialSettings.DefaultSalesDiscountCapPercent,
                UpdatedAtUtc = SeededAtUtc,
                UpdatedBy = Guid.Empty,
            }
        );
    }
}
