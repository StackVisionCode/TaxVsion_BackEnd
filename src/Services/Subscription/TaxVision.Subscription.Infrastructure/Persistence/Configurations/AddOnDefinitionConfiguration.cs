using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using TaxVision.Subscription.Domain.AddOns;
using TaxVision.Subscription.Domain.ValueObjects;

namespace TaxVision.Subscription.Infrastructure.Persistence.Configurations;

public sealed class AddOnDefinitionConfiguration : IEntityTypeConfiguration<AddOnDefinition>
{
    public void Configure(EntityTypeBuilder<AddOnDefinition> builder)
    {
        builder.ToTable("AddOnDefinitions");
        builder.HasKey(definition => definition.Id);

        builder
            .Property(definition => definition.Code)
            .HasConversion(code => code.Value, value => AddOnCode.Create(value).Value)
            .HasMaxLength(50)
            .IsRequired();
        builder.HasIndex(definition => definition.Code).IsUnique();

        builder.Property(definition => definition.Name).HasMaxLength(200).IsRequired();
        builder.Property(definition => definition.Description).HasMaxLength(2000).IsRequired();
        builder.Property(definition => definition.Category).HasMaxLength(50).IsRequired();
        builder.Property(definition => definition.Status).HasConversion<string>().HasMaxLength(30).IsRequired();
        builder.Property(definition => definition.AllowMultipleInstances).IsRequired();
        builder.Property(definition => definition.MutexGroup).HasMaxLength(32);
        builder.MapLabels(definition => definition.Labels);

        // Inv. 08 F2: cómo se vende y se presenta, y sus requisitos (claves separadas por coma).
        builder.Property(definition => definition.MaxQuantityPerPurchase);
        builder.Property(definition => definition.SortOrder).IsRequired();
        builder
            .Property(definition => definition.DisplayCategory)
            .HasMaxLength(AddOnDraftSettings.DisplayCategoryMaxLength);
        MapKeyList(builder, "_prerequisitesAll", "PrerequisitesAllOf");
        MapKeyList(builder, "_prerequisitesAny", "PrerequisitesAnyOf");

        var billingCyclesConverter = new ValueConverter<List<BillingCycle>, string>(
            cycles => string.Join(',', cycles),
            csv => ParseBillingCycles(csv)
        );
        var billingCyclesComparer = new ValueComparer<List<BillingCycle>>(
            (a, b) => (a ?? new()).SequenceEqual(b ?? new()),
            list => list.Aggregate(0, (hash, cycle) => HashCode.Combine(hash, cycle)),
            list => list.ToList()
        );

        builder
            .Property<List<BillingCycle>>("_supportedBillingCycles")
            .HasColumnName("SupportedBillingCycles")
            .HasConversion(billingCyclesConverter)
            .HasMaxLength(200)
            .Metadata.SetValueComparer(billingCyclesComparer);

        builder
            .HasMany(definition => definition.Features)
            .WithOne()
            .HasForeignKey(feature => feature.AddOnDefinitionId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(definition => definition.Features).UsePropertyAccessMode(PropertyAccessMode.Field);

        builder
            .HasMany(definition => definition.Entitlements)
            .WithOne()
            .HasForeignKey(entitlement => entitlement.AddOnDefinitionId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(definition => definition.Entitlements).UsePropertyAccessMode(PropertyAccessMode.Field);

        builder
            .HasMany(definition => definition.PriceTiers)
            .WithOne()
            .HasForeignKey(tier => tier.AddOnDefinitionId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(definition => definition.PriceTiers).UsePropertyAccessMode(PropertyAccessMode.Field);

        // PRC-01: ediciones de precio inmutables; la vigente queda en la definición.
        builder.Property(definition => definition.PriceVersion).IsRequired();
        builder
            .HasMany(definition => definition.PriceEditions)
            .WithOne()
            .HasForeignKey(edition => edition.AddOnDefinitionId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(definition => definition.PriceEditions).UsePropertyAccessMode(PropertyAccessMode.Field);
    }

    private static void MapKeyList(EntityTypeBuilder<AddOnDefinition> builder, string field, string column)
    {
        var converter = new ValueConverter<List<string>, string>(
            keys => string.Join(',', keys),
            csv => csv.Split(',', StringSplitOptions.RemoveEmptyEntries).ToList()
        );
        var comparer = new ValueComparer<List<string>>(
            (a, b) => (a ?? new()).SequenceEqual(b ?? new()),
            list => list.Aggregate(0, (hash, key) => HashCode.Combine(hash, key)),
            list => list.ToList()
        );
        builder
            .Property<List<string>>(field)
            .HasColumnName(column)
            .HasConversion(converter)
            .HasMaxLength(1100)
            .IsRequired()
            .Metadata.SetValueComparer(comparer);
    }

    private static List<BillingCycle> ParseBillingCycles(string csv) =>
        string.IsNullOrEmpty(csv)
            ? []
            : csv.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(Enum.Parse<BillingCycle>).ToList();
}
