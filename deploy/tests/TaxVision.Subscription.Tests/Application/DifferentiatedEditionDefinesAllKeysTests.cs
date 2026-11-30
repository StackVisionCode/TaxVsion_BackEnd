using BuildingBlocks.Entitlements;
using TaxVision.Subscription.Application.Catalog.Revisions;
using TaxVision.Subscription.Domain.Plans;
using static TaxVision.Subscription.Tests.TestDoubles.CommercialCatalogFixture;

namespace TaxVision.Subscription.Tests.Application;

/// <summary>
/// Regla 7–8 del anexo de seeds: una edición diferenciada define todas las claves del registro de forma explícita, así
/// el reconciliador de arranque no tiene nada que rellenar con el valor de plataforma.
/// </summary>
public sealed class DifferentiatedEditionDefinesAllKeysTests
{
    [Theory]
    [InlineData("pro")]
    [InlineData("starter")]
    public void The_matrix_names_every_platform_key(string planCode)
    {
        var matrix = CommercialEditionsRevision.MatrixFor(planCode)!.Select(seed => seed.Key).ToHashSet();

        var missing = EntitlementKeyCatalog
            .PlatformDefaults.Select(seed => seed.Key)
            .Where(key => !matrix.Contains(key));

        Assert.Empty(missing);
    }

    [Theory]
    [InlineData("pro")]
    [InlineData("starter")]
    public async Task The_new_edition_defines_every_registry_key_and_leaves_nothing_to_the_reconciler(string planCode)
    {
        var plan = Plan(planCode);

        await ApplyAsync(new CommercialEditionsRevision(), [plan]);
        var draft = plan.GetPublishedVersion()!;

        var defined = draft.Entitlements.Select(entitlement => entitlement.Key.Value).ToHashSet();
        Assert.Empty(
            EntitlementKeyRegistry.All.Select(descriptor => descriptor.Key).Where(key => !defined.Contains(key))
        );
        Assert.Empty(EntitlementKeyCatalog.MissingFrom(draft));
    }

    [Theory]
    [InlineData("pro")]
    [InlineData("starter")]
    public void Every_matrix_value_fits_its_technical_range(string planCode)
    {
        foreach (var seed in CommercialEditionsRevision.MatrixFor(planCode)!)
        {
            var descriptor = EntitlementKeyRegistry.Find(seed.Key)!;
            var value = EntitlementValue.Parse(seed.DefaultValue);
            if (value.IsFailure)
                continue; // texto (canales, grupos)
            Assert.Equal(EntitlementRangeVerdict.Within, descriptor.CheckRange(value.Value));
        }
    }
}
