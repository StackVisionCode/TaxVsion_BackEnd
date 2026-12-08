using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaxVision.Mobile.Domain.Trips;

namespace TaxVision.Mobile.Infrastructure.Persistence.Configurations;

/// <summary>Catálogo global de tasas del IRS, sembrado desde <see cref="IrsStandardMileageRates"/>.</summary>
public sealed class StandardMileageRateConfiguration : IEntityTypeConfiguration<StandardMileageRate>
{
    public void Configure(EntityTypeBuilder<StandardMileageRate> b)
    {
        b.ToTable(
            "MobileStandardMileageRates",
            t =>
                t.HasCheckConstraint(
                    "CK_MobileStandardMileageRates_Rate",
                    "[RatePerMile] >= 0 AND [RatePerMile] <= 1000"
                )
        );
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Purpose).HasMaxLength(16);
        b.Property(x => x.Currency).HasMaxLength(3);
        b.Property(x => x.Source).HasMaxLength(StandardMileageRate.MaxSourceLength);
        b.Property(x => x.SourceUrl).HasMaxLength(StandardMileageRate.MaxUrlLength);
        b.Property(x => x.Reason).HasMaxLength(StandardMileageRate.MaxReasonLength);
        b.Property(x => x.ClosedReason).HasMaxLength(StandardMileageRate.MaxReasonLength);
        // Dos operadores sobre la misma versión: el segundo recibe un conflicto.
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(16).IsConcurrencyToken();
        b.Property(x => x.RatePerMile).HasPrecision(10, 4);
        b.HasIndex(x => new
            {
                x.Purpose,
                x.EffectiveFrom,
                x.Version,
            })
            .IsUnique();
        // Una sola versión publicada por propósito y fecha.
        b.HasIndex(x => new { x.Purpose, x.EffectiveFrom })
            .IsUnique()
            .HasFilter("[Status] = 'Published'")
            .HasDatabaseName("UX_MobileStandardMileageRates_Published");
        b.HasData(
            IrsStandardMileageRates.All.Select(p =>
                StandardMileageRate.Seed(
                    p,
                    IrsStandardMileageRates.SourceFor(p.EffectiveFrom),
                    IrsStandardMileageRates.SourceUrl,
                    IrsStandardMileageRates.VerifiedAtUtc
                )
            )
        );
    }
}

public sealed class StaffMileageAccessLogConfiguration : IEntityTypeConfiguration<StaffMileageAccessLog>
{
    public void Configure(EntityTypeBuilder<StaffMileageAccessLog> b)
    {
        b.ToTable("MobileStaffAccessLogs");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Action).HasMaxLength(32);
        b.HasIndex(x => new
        {
            x.TenantId,
            x.CustomerId,
            x.OccurredAtUtc,
        });
    }
}
