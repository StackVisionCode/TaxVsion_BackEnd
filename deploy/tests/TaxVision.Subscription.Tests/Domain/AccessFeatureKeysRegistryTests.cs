using BuildingBlocks.Entitlements;
using TaxVision.Subscription.Domain.Catalog;
using TaxVision.Subscription.Domain.Entitlements;
using TaxVision.Subscription.Domain.Plans;
using TaxVision.Subscription.Domain.ValueObjects;

namespace TaxVision.Subscription.Tests.Domain;

/// <summary>
/// COM-011 y COM-014b: las tres claves de acceso y el tope de buzones están en el catálogo de plataforma con el
/// comportamiento heredado. Una edición que no las define las recibe así en la foto: nadie pierde nada.
/// </summary>
public sealed class AccessFeatureKeysRegistryTests
{
    [Theory]
    [InlineData("access.client_portal", "True")]
    [InlineData("access.client_mobile", "True")]
    [InlineData("access.crm_mobile", "True")]
    [InlineData("email.max_connected_mailboxes", "unlimited")]
    public void Platform_value_keeps_todays_behaviour(string key, string expected)
    {
        var seed = EntitlementKeyCatalog.PlatformDefaults.SingleOrDefault(s => s.Key == key);

        Assert.NotNull(seed);
        Assert.Equal(expected, seed.DefaultValue);
        Assert.NotNull(EntitlementKeyRegistry.Find(key));
    }

    [Fact]
    public void An_edition_without_the_keys_gets_them_in_the_snapshot_with_the_platform_value()
    {
        var version = SubscriptionPlanVersion.Create(Guid.NewGuid(), 1, 14, [BillingCycle.Monthly]).Value;
        version.AddEntitlementDefinition(
            PlanEntitlementDefinition
                .Create(version.Id, EntitlementKey.Create("seats.max").Value, EntitlementValueType.Int, "25", "seats")
                .Value
        );

        var entries = ContractedEntitlementPolicy
            .BaseEntries(version, [Module.Create("customers", "customers", "customers").Value], grantsAccess: true)
            .Value;

        Assert.Equal("True", entries["access.client_portal"].Value);
        Assert.Equal("True", entries["access.client_mobile"].Value);
        Assert.Equal("True", entries["access.crm_mobile"].Value);
        Assert.Equal("unlimited", entries["email.max_connected_mailboxes"].Value);
    }

    [Theory]
    [InlineData("unlimited", true)]
    [InlineData("5", true)]
    [InlineData("100000", false)]
    public void Connected_mailboxes_accepts_unlimited_and_a_number_in_range(string value, bool accepted)
    {
        var result = EntitlementValueRules.Check(
            "email.max_connected_mailboxes",
            value,
            EntitlementValueRules.PlanEntitlementCodes
        );

        Assert.Equal(accepted, result.IsSuccess);
    }
}
