using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaxVision.Mobile.Domain.Trips;

namespace TaxVision.Mobile.Infrastructure.Persistence.Configurations;

/// <summary>Historial de la deducción de los viajes cerrados.</summary>
public sealed class TripDeductionChangeConfiguration : IEntityTypeConfiguration<TripDeductionChange>
{
    public void Configure(EntityTypeBuilder<TripDeductionChange> b)
    {
        b.ToTable("MobileTripDeductionChanges");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Cause).HasMaxLength(32);
        b.Property(x => x.PurposeBefore).HasMaxLength(16);
        b.Property(x => x.PurposeAfter).HasMaxLength(16);
        b.Property(x => x.RateBefore).HasPrecision(10, 4);
        b.Property(x => x.RateAfter).HasPrecision(10, 4);
        b.Property(x => x.AmountBefore).HasPrecision(19, 2);
        b.Property(x => x.AmountAfter).HasPrecision(19, 2);
        b.Property(x => x.Reason).HasMaxLength(StandardMileageRate.MaxReasonLength);
        b.HasIndex(x => new
        {
            x.TenantId,
            x.TripId,
            x.AtUtc,
        });
    }
}
