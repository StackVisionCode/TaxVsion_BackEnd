using TaxVision.Subscription.Application.AddOns.Queries;
using TaxVision.Subscription.Domain.AddOns;
using TaxVision.Subscription.Infrastructure.Persistence;
using static TaxVision.Subscription.Tests.TestDoubles.CommercialCatalogFixture;

namespace TaxVision.Subscription.Tests.Application;

/// <summary>F9/F10: cada add-on expone lo que concede; el CRM deja de deducir el tamaño de un pack de su nombre.</summary>
public sealed class AddOnGrantsContractTests
{
    [Fact]
    public void A_storage_pack_exposes_its_bytes()
    {
        var pack = SubscriptionAddOnCatalogSeeder.BuildQuotaDefinition(QuotaAddOnCatalog.All[1], DateTime.UtcNow);

        var grant = Assert.Single(AddOnGrants.Of(pack));

        Assert.Equal(
            ("storage.max_bytes", "Long", "5368709120", "Sum"),
            (grant.Key, grant.ValueType, grant.Amount, grant.MergeStrategy)
        );
    }

    [Fact]
    public void A_module_addon_exposes_its_module_and_mileage_the_client_app()
    {
        var mileage = ModuleShadow("mileage");
        mileage.GrantFeatureAlso(
            TaxVision.Subscription.Domain.ValueObjects.EntitlementKey.Create("access.client_mobile").Value,
            Guid.Empty,
            DateTime.UtcNow
        );

        var grants = AddOnGrants.Of(mileage);

        Assert.Equal(["access.client_mobile", "module.mileage"], grants.Select(g => g.Key).Order());
        Assert.All(grants, g => Assert.Equal("Or", g.MergeStrategy));
    }
}
