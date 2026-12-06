using TaxVision.Subscription.Application.Catalog.Revisions;
using TaxVision.Subscription.Domain.Plans;
using TaxVision.Subscription.Domain.ValueObjects;
using TaxVision.Subscription.Tests.TestDoubles;

namespace TaxVision.Subscription.Tests.Application;

/// <summary>
/// V2-F6-L12: una revisión de catálogo aprobada sigue aplicándose, pero no pisa el precio que un operador publicó
/// después; aplica el resto de sus términos sobre ese precio.
/// </summary>
public sealed class CatalogRevisionTests
{
    private static readonly Guid Operator = Guid.NewGuid();

    [Fact]
    public async Task Does_not_override_operator_price_edit()
    {
        var enterprise = CommercialCatalogFixture.Plan("enterprise", seats: 1);
        var plans = new[]
        {
            enterprise,
            CommercialCatalogFixture.Plan("pro"),
            CommercialCatalogFixture.Plan("starter"),
        };
        Assert.True(enterprise.RevisePrices(149m, 1490m, Operator, DateTime.UtcNow).Value);

        var applied = await CommercialCatalogFixture.ApplyAsync(new R2SingleEnterpriseRevision(), plans);

        Assert.True(applied.IsSuccess, applied.IsFailure ? applied.Error.Message : null);
        var terms = CommercialTerms.Of(enterprise.GetPublishedVersion()!);
        Assert.Equal(149m, terms.Prices[BillingCycle.Monthly].Amount);
        Assert.Equal(1490m, terms.Prices[BillingCycle.Yearly].Amount);
        // El resto de la revisión sí se aplica.
        Assert.Equal(3, terms.SeatsMax);
        Assert.True(enterprise.IsOnSale);
    }

    [Fact]
    public async Task Still_sets_the_price_of_an_edition_no_operator_edited()
    {
        var enterprise = CommercialCatalogFixture.Plan("enterprise", monthly: 79m, yearly: 799m);
        var plans = new[]
        {
            enterprise,
            CommercialCatalogFixture.Plan("pro"),
            CommercialCatalogFixture.Plan("starter"),
        };

        await CommercialCatalogFixture.ApplyAsync(new R2SingleEnterpriseRevision(), plans);

        Assert.Equal(99m, CommercialTerms.Of(enterprise.GetPublishedVersion()!).Prices[BillingCycle.Monthly].Amount);
    }
}
