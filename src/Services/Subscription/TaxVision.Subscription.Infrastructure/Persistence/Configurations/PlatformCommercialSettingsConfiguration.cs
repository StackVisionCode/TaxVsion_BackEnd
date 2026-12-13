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
        // CP-03: las filas existentes toman los plazos de D-12.
        builder
            .Property(settings => settings.UnpaidClosureGraceDays)
            .HasDefaultValue(PlatformCommercialSettings.DefaultUnpaidClosureGraceDays);
        builder
            .Property(settings => settings.ClosureExportWindowDays)
            .HasDefaultValue(PlatformCommercialSettings.DefaultClosureExportWindowDays);
        // D-78: la fila existente toma los 30 días de la prueba vencida.
        builder
            .Property(settings => settings.TrialExpiredClosureDays)
            .HasDefaultValue(PlatformCommercialSettings.DefaultTrialExpiredClosureDays);
        builder.HasData(
            new
            {
                Id = PlatformCommercialSettings.PlatformId,
                MaxPeriodExtensionDays = PlatformCommercialSettings.DefaultMaxPeriodExtensionDays,
                SalesDiscountCapPercent = PlatformCommercialSettings.DefaultSalesDiscountCapPercent,
                UnpaidClosureGraceDays = PlatformCommercialSettings.DefaultUnpaidClosureGraceDays,
                ClosureExportWindowDays = PlatformCommercialSettings.DefaultClosureExportWindowDays,
                TrialExpiredClosureDays = PlatformCommercialSettings.DefaultTrialExpiredClosureDays,
                UpdatedAtUtc = SeededAtUtc,
                UpdatedBy = Guid.Empty,
            }
        );
    }
}
