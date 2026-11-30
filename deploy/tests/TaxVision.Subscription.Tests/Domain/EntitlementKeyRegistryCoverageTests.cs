using BuildingBlocks.Entitlements;
using TaxVision.Subscription.Domain.Entitlements;
using TaxVision.Subscription.Domain.Plans;
using Xunit;

namespace TaxVision.Subscription.Tests.Domain;

/// <summary>
/// El registro tipado (BuildingBlocks) y el catálogo de valores de Subscription describen las mismas claves y con el
/// mismo tipo. Mismo molde que <see cref="ModuleCatalogKnownModulesTests"/>.
/// </summary>
public sealed class EntitlementKeyRegistryCoverageTests
{
    private static readonly (string Key, EntitlementValueType Type)[] CommercialKeys =
    [
        (CommercialTerms.SeatsMaxKey, EntitlementValueType.Int),
        (CommercialTerms.InvitationsMaxPendingKey, EntitlementValueType.Int),
        (CommercialTerms.StorageMaxBytesKey, EntitlementValueType.Long),
    ];

    private static IEnumerable<(string Key, EntitlementValueType Type)> SubscriptionKeys() =>
        [.. CommercialKeys, .. EntitlementKeyCatalog.PlatformDefaults.Select(seed => (seed.Key, seed.ValueType))];

    [Fact]
    public void Every_key_with_a_value_has_a_descriptor_and_the_other_way_round()
    {
        var withValue = SubscriptionKeys().Select(item => item.Key).ToHashSet(StringComparer.Ordinal);
        var described = EntitlementKeyRegistry.All.Select(d => d.Key).ToHashSet(StringComparer.Ordinal);

        Assert.True(
            withValue.SetEquals(described),
            string.Join(", ", withValue.Except(described).Concat(described.Except(withValue)))
        );
    }

    [Fact]
    public void Descriptor_type_matches_the_type_of_the_value()
    {
        foreach (var (key, type) in SubscriptionKeys())
            Assert.Equal(type.ToString(), EntitlementKeyRegistry.Find(key)!.ValueType.ToString());
    }

    [Fact]
    public void Every_platform_default_fits_its_technical_range()
    {
        foreach (var seed in EntitlementKeyCatalog.PlatformDefaults)
            Assert.True(
                EntitlementValueRules
                    .Check(seed.Key, seed.DefaultValue, EntitlementValueRules.PlanEntitlementCodes)
                    .IsSuccess,
                seed.Key
            );
    }

    [Fact]
    public void Overridable_keys_come_from_the_registry_with_its_type()
    {
        foreach (var descriptor in EntitlementKeyRegistry.All)
        {
            var resolved = OverridableEntitlementKeys.Resolve(descriptor.Key, []);

            Assert.True(resolved.IsSuccess, descriptor.Key);
            Assert.Equal(descriptor.ValueType.ToString(), resolved.Value.ValueType.ToString());
        }
    }
}
