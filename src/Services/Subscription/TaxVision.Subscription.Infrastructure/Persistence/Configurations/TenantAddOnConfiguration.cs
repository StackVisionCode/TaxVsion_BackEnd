using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaxVision.Subscription.Domain.AddOns;

namespace TaxVision.Subscription.Infrastructure.Persistence.Configurations;

public sealed class TenantAddOnConfiguration : IEntityTypeConfiguration<TenantAddOn>
{
    public void Configure(EntityTypeBuilder<TenantAddOn> builder)
    {
        builder.ToTable("TenantAddOns");
        builder.HasKey(addOn => addOn.Id);

        builder.Property(addOn => addOn.TenantId).IsRequired();
        builder.Property(addOn => addOn.RowVersion).IsRowVersion();
        builder.Property(addOn => addOn.AddOnDefinitionId).IsRequired();
        builder.Property(addOn => addOn.AddOnCode).HasMaxLength(50).IsRequired();
        builder.Property(addOn => addOn.Status).HasConversion<string>().HasMaxLength(30).IsRequired();
        builder.Property(addOn => addOn.Quantity).IsRequired();
        builder.Property(addOn => addOn.BillingCycle).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(addOn => addOn.CancellationReason).HasMaxLength(500);
        builder.Property(addOn => addOn.SuspensionReason).HasMaxLength(500);

        // Bajada de tamaño programada para la renovación.
        builder.Property(addOn => addOn.PendingAddOnCode).HasMaxLength(50);
        builder.Property(addOn => addOn.PendingUnitPriceAmount).HasPrecision(18, 4);
        builder.Property(addOn => addOn.PendingUnitPriceCurrency).HasMaxLength(3);
        builder.Ignore(addOn => addOn.PendingUnitPrice);
        builder.Ignore(addOn => addOn.HasScheduledTierChange);
        builder.Property(addOn => addOn.TierChangeSkippedReason).HasMaxLength(100);

        // PRC-02: edición comprada y sus dos precios; PRC-01: precio agendado por una migración.
        builder.Property(holding => holding.ContractedMonthlyAmount).HasPrecision(18, 4);
        builder.Property(holding => holding.ContractedYearlyAmount).HasPrecision(18, 4);
        builder.Property(holding => holding.ScheduledMonthlyAmount).HasPrecision(18, 4);
        builder.Property(holding => holding.ScheduledYearlyAmount).HasPrecision(18, 4);
        builder.Ignore(holding => holding.ContractedPrice);
        builder.Ignore(holding => holding.ScheduledPrice);
        builder.Ignore(holding => holding.IsLive);

        builder.OwnsOne(
            addOn => addOn.UnitPrice,
            money =>
            {
                money.Property(m => m.Amount).HasColumnName("UnitPriceAmount").HasPrecision(18, 4).IsRequired();
                money.Property(m => m.Currency).HasColumnName("UnitPriceCurrency").HasMaxLength(3).IsRequired();
            }
        );

        builder.HasIndex(addOn => new { addOn.TenantId, addOn.Status });

        builder
            .HasIndex(addOn => addOn.NextRenewalAtUtc)
            .HasFilter("[Status] = 'Active' AND [AutoRenew] = 1")
            .HasDatabaseName("IX_TenantAddOns_NextRenewalAtUtc");

        builder
            .HasMany(addOn => addOn.Renewals)
            .WithOne()
            .HasForeignKey(renewal => renewal.TenantAddOnId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(addOn => addOn.Renewals).UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}
