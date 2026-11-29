using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaxVision.Subscription.Domain.Catalog;
using TaxVision.Subscription.Domain.Seats;

namespace TaxVision.Subscription.Infrastructure.Persistence.Configurations;

public sealed class SeatPriceEditionConfiguration : IEntityTypeConfiguration<SeatPriceEdition>
{
    public void Configure(EntityTypeBuilder<SeatPriceEdition> builder)
    {
        builder.ToTable("SeatPriceEditions");
        builder.HasKey(edition => edition.Id);

        // Id del dominio y cuelga de SeatPricing._priceEditions (HasMany) -> ValueGeneratedNever().
        builder.Property(edition => edition.Id).ValueGeneratedNever();
        builder.Property(edition => edition.SeatPricingId).IsRequired();
        builder.Property(edition => edition.SeatType).HasConversion<string>().HasMaxLength(30).IsRequired();
        builder.Property(edition => edition.Version).IsRequired();
        builder.Property(edition => edition.EffectiveFromUtc).IsRequired();
        builder.Property(edition => edition.Reason).HasMaxLength(CatalogAuditEntry.MaxReasonLength);

        builder.OwnsOne(
            edition => edition.Monthly,
            money =>
            {
                money.Property(m => m.Amount).HasColumnName("MonthlyAmount").HasPrecision(18, 4).IsRequired();
                money.Property(m => m.Currency).HasColumnName("MonthlyCurrency").HasMaxLength(3).IsRequired();
            }
        );
        builder.OwnsOne(
            edition => edition.Yearly,
            money =>
            {
                money.Property(m => m.Amount).HasColumnName("YearlyAmount").HasPrecision(18, 4).IsRequired();
                money.Property(m => m.Currency).HasColumnName("YearlyCurrency").HasMaxLength(3).IsRequired();
            }
        );

        builder
            .HasIndex(edition => new
            {
                edition.SeatPricingId,
                edition.SeatType,
                edition.Version,
            })
            .IsUnique();
    }
}
