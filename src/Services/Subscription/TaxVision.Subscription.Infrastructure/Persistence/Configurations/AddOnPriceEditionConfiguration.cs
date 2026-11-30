using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaxVision.Subscription.Domain.AddOns;
using TaxVision.Subscription.Domain.Catalog;

namespace TaxVision.Subscription.Infrastructure.Persistence.Configurations;

public sealed class AddOnPriceEditionConfiguration : IEntityTypeConfiguration<AddOnPriceEdition>
{
    public void Configure(EntityTypeBuilder<AddOnPriceEdition> builder)
    {
        builder.ToTable("AddOnPriceEditions");
        builder.HasKey(edition => edition.Id);

        // Id del dominio y cuelga de AddOnDefinition._priceEditions (HasMany) -> ValueGeneratedNever().
        builder.Property(edition => edition.Id).ValueGeneratedNever();
        builder.Property(edition => edition.AddOnDefinitionId).IsRequired();
        builder.Property(edition => edition.Version).IsRequired();
        builder.Property(edition => edition.EffectiveFromUtc).IsRequired();
        builder.Property(edition => edition.Reason).HasMaxLength(CatalogAuditEntry.MaxReasonLength);
        builder.HasIndex(edition => new { edition.AddOnDefinitionId, edition.Version }).IsUnique();

        builder
            .HasMany(edition => edition.Tiers)
            .WithOne()
            .HasForeignKey(tier => tier.AddOnPriceEditionId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(edition => edition.Tiers).UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}
