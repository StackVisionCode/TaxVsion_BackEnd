using TaxVision.Subscription.Domain.AddOns;
using TaxVision.Subscription.Domain.ValueObjects;

namespace TaxVision.Subscription.Tests.Domain;

// PRC-01: un precio nuevo de add-on abre una edición nueva e inmutable; el mismo precio no abre nada.
public sealed class AddOnPriceEditionTests
{
    private static readonly DateTime Now = new(2026, 11, 29, 12, 0, 0, DateTimeKind.Utc);
    private static readonly Guid Admin = Guid.NewGuid();

    [Fact]
    public void Publishing_opens_the_first_price_edition()
    {
        var definition = Published((BillingCycle.Monthly, 1, null, 10m), (BillingCycle.Yearly, 1, null, 100m));

        var edition = Assert.Single(definition.PriceEditions);
        Assert.Equal(1, edition.Version);
        Assert.Equal(1, definition.PriceVersion);
        Assert.Equal(edition.Id, definition.CurrentPriceEditionId);
    }

    [Fact]
    public void A_new_price_opens_a_new_edition_and_keeps_the_previous_one_intact()
    {
        var definition = Published((BillingCycle.Monthly, 1, null, 10m), (BillingCycle.Yearly, 1, null, 100m));
        var first = Assert.Single(definition.PriceEditions);

        var revised = definition.RevisePrices(Usd(12m), Usd(120m), "Annual review", Admin, Now);

        Assert.True(revised.IsSuccess, revised.IsFailure ? revised.Error.Code : null);
        Assert.True(revised.Value);
        Assert.Equal(2, definition.PriceVersion);
        Assert.Equal(2, definition.PriceEditions.Count);
        var second = definition.PriceEditions.Single(edition => edition.Version == 2);
        Assert.Equal(second.Id, definition.CurrentPriceEditionId);
        Assert.Equal("Annual review", second.Reason);
        Assert.Equal(10m, first.UnitPriceFor(BillingCycle.Monthly, 1)!.Amount);
        Assert.Equal(12m, second.UnitPriceFor(BillingCycle.Monthly, 1)!.Amount);
        Assert.Equal(12m, definition.ResolveUnitPrice(BillingCycle.Monthly, 1).Value.Amount);
        Assert.Equal(120m, definition.ResolveUnitPrice(BillingCycle.Yearly, 1).Value.Amount);
    }

    [Fact]
    public void The_same_price_opens_no_edition()
    {
        var definition = Published((BillingCycle.Monthly, 1, null, 10m), (BillingCycle.Yearly, 1, null, 100m));

        var revised = definition.RevisePrices(Usd(10m), Usd(100m), "No change", Admin, Now);

        Assert.True(revised.IsSuccess);
        Assert.False(revised.Value);
        Assert.Single(definition.PriceEditions);
        Assert.Equal(1, definition.PriceVersion);
    }

    // PRICE-GAP-04: los tramos por cantidad pasan a la edición nueva; el primero toma el precio pedido y los
    // demás conservan su proporción.
    [Fact]
    public void Quantity_tiers_are_cloned_into_the_new_edition()
    {
        var definition = Published(
            (BillingCycle.Monthly, 1, 4, 10m),
            (BillingCycle.Monthly, 5, null, 8m),
            (BillingCycle.Yearly, 1, null, 100m)
        );

        var revised = definition.RevisePrices(Usd(15m), Usd(150m), "Repricing", Admin, Now);

        Assert.True(revised.IsSuccess, revised.IsFailure ? revised.Error.Code : null);
        Assert.Equal(3, definition.PriceTiers.Count);
        Assert.Equal(15m, definition.ResolveUnitPrice(BillingCycle.Monthly, 2).Value.Amount);
        Assert.Equal(12m, definition.ResolveUnitPrice(BillingCycle.Monthly, 6).Value.Amount);
        Assert.Equal(150m, definition.ResolveUnitPrice(BillingCycle.Yearly, 6).Value.Amount);
        var edition = definition.PriceEditions.Single(e => e.Version == 2);
        Assert.Equal(3, edition.Tiers.Count);
        Assert.Equal(12m, edition.UnitPriceFor(BillingCycle.Monthly, 9)!.Amount);
    }

    [Fact]
    public void A_purchase_keeps_its_edition_and_both_prices()
    {
        var definition = Published((BillingCycle.Monthly, 1, null, 10m), (BillingCycle.Yearly, 1, null, 100m));

        var addOn = TenantAddOn
            .Purchase(Guid.NewGuid(), definition, 1, Usd(10m), BillingCycle.Monthly, true, Admin, Now)
            .Value;

        Assert.Equal(definition.CurrentPriceEditionId, addOn.ContractedPrice.EditionId);
        Assert.Equal(10m, addOn.ContractedPrice.Monthly!.Amount);
        Assert.Equal(100m, addOn.ContractedPrice.Yearly!.Amount);
    }

    private static Money Usd(decimal amount) => Money.Create(amount, "USD").Value;

    internal static AddOnDefinition Published(params (BillingCycle Cycle, int Min, int? Max, decimal Amount)[] tiers)
    {
        var definition = AddOnDefinition
            .Create(
                AddOnCode.Create("storage.small").Value,
                "Storage +10 GB",
                "Extra storage",
                "quota",
                true,
                [BillingCycle.Monthly, BillingCycle.Yearly],
                Admin,
                Now
            )
            .Value;
        foreach (var (cycle, min, max, amount) in tiers)
            definition.AddPriceTier(AddOnPriceTier.Create(definition.Id, cycle, min, max, Usd(amount)).Value);
        definition.Publish(Admin, Now);
        return definition;
    }
}
