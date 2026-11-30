using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaxVision.Subscription.Domain.AddOns;

namespace TaxVision.Subscription.Infrastructure.Persistence.Configurations;

public sealed class AddOnPriceEditionTierConfiguration : IEntityTypeConfiguration<AddOnPriceEditionTier>
{
    public void Configure(EntityTypeBuilder<AddOnPriceEditionTier> builder)
    {
        builder.ToTable("AddOnPriceEditionTiers");
        builder.HasKey(tier => tier.Id);

        // Id del dominio y cuelga de AddOnPriceEdition._tiers (HasMany) -> ValueGeneratedNever().
        builder.Property(tier => tier.Id).ValueGeneratedNever();
        builder.Property(tier => tier.AddOnPriceEditionId).IsRequired();
        builder.Property(tier => tier.BillingCycle).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(tier => tier.MinQuantity).IsRequired();
        builder.Property(tier => tier.MaxQuantity);
        builder.Ignore(tier => tier.Terms);

        builder.OwnsOne(
            tier => tier.UnitAmount,
            money =>
            {
                money.Property(m => m.Amount).HasColumnName("UnitAmount").HasPrecision(18, 4).IsRequired();
                money.Property(m => m.Currency).HasColumnName("Currency").HasMaxLength(3).IsRequired();
            }
        );

        builder.HasIndex(tier => tier.AddOnPriceEditionId);
    }
}
