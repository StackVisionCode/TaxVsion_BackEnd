using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using TaxVision.Subscription.Application.Platform;
using TaxVision.Subscription.Application.Seats.Commands.SetSeatPrices;
using TaxVision.Subscription.Domain.Seats;
using TaxVision.Subscription.Domain.ValueObjects;
using TaxVision.Subscription.Tests.TestDoubles;
using Xunit;

namespace TaxVision.Subscription.Tests.Application;

/// <summary>El PlatformAdmin edita el precio mensual/anual de un tipo de asiento en el catálogo global.</summary>
public sealed class SetSeatPricesHandlerTests
{
    private static SeatPricing CatalogWithStandard(decimal monthly, decimal yearly)
    {
        var pricing = SeatPricing.Seed(Guid.NewGuid(), DateTime.UtcNow);
        pricing.AddPriceTier(
            SeatPriceTier
                .Create(pricing.Id, SeatType.Standard, BillingCycle.Monthly, Money.Create(monthly, "USD").Value)
                .Value
        );
        pricing.AddPriceTier(
            SeatPriceTier
                .Create(pricing.Id, SeatType.Standard, BillingCycle.Yearly, Money.Create(yearly, "USD").Value)
                .Value
        );
        return pricing;
    }

    [Fact]
    public async Task Updates_the_price_and_saves()
    {
        var pricing = CatalogWithStandard(12m, 120m);
        var unitOfWork = new FakeUnitOfWork();

        var result = await SetSeatPricesHandler.Handle(
            new SetSeatPricesCommand(
                "Standard",
                MonthlyUsd: 20m,
                YearlyUsd: 200m,
                ActorUserId: Guid.NewGuid(),
                Reason: "Repricing"
            ),
            new FakeSeatPricingRepository(pricing),
            unitOfWork,
            new InMemoryCatalogAuditLog(),
            new FakeCorrelationContext(),
            new CapturingMessageBus(),
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        Assert.Equal(1, unitOfWork.SaveChangesCallCount);
        Assert.Equal(20m, pricing.ResolveUnitPrice(SeatType.Standard, BillingCycle.Monthly).Value.Amount);
        Assert.Equal(200m, pricing.ResolveUnitPrice(SeatType.Standard, BillingCycle.Yearly).Value.Amount);
    }

    [Fact]
    public async Task Fails_for_an_unknown_seat_type()
    {
        var unitOfWork = new FakeUnitOfWork();

        var result = await SetSeatPricesHandler.Handle(
            new SetSeatPricesCommand(
                "Bogus",
                MonthlyUsd: 20m,
                YearlyUsd: 200m,
                ActorUserId: Guid.NewGuid(),
                Reason: "Repricing"
            ),
            new FakeSeatPricingRepository(CatalogWithStandard(12m, 120m)),
            unitOfWork,
            new InMemoryCatalogAuditLog(),
            new FakeCorrelationContext(),
            new CapturingMessageBus(),
            CancellationToken.None
        );

        Assert.True(result.IsFailure);
        Assert.Equal("Seat.InvalidType", result.Error.Code);
        Assert.Equal(0, unitOfWork.SaveChangesCallCount);
    }

    [Fact]
    public async Task Fails_when_the_catalog_does_not_exist()
    {
        var unitOfWork = new FakeUnitOfWork();

        var result = await SetSeatPricesHandler.Handle(
            new SetSeatPricesCommand(
                "Standard",
                MonthlyUsd: 20m,
                YearlyUsd: 200m,
                ActorUserId: Guid.NewGuid(),
                Reason: "Repricing"
            ),
            new FakeSeatPricingRepository(pricing: null),
            unitOfWork,
            new InMemoryCatalogAuditLog(),
            new FakeCorrelationContext(),
            new CapturingMessageBus(),
            CancellationToken.None
        );

        Assert.True(result.IsFailure);
        Assert.Equal("SeatPricing.NotFound", result.Error.Code);
        Assert.Equal(0, unitOfWork.SaveChangesCallCount);
    }

    // PRICE-GAP-06: el cambio de precio de asiento avisa al catálogo, como el de plan y add-on.
    [Fact]
    public async Task Publishes_catalog_changed_with_the_correlation()
    {
        var pricing = CatalogWithStandard(12m, 120m);
        var bus = new CapturingMessageBus();

        var result = await SetSeatPricesHandler.Handle(
            new SetSeatPricesCommand("Standard", 20m, 200m, Guid.NewGuid(), "Repricing"),
            new FakeSeatPricingRepository(pricing),
            new FakeUnitOfWork(),
            new InMemoryCatalogAuditLog(),
            new FakeCorrelationContext(),
            bus,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        var changed = Assert.IsType<CatalogChangedIntegrationEvent>(Assert.Single(bus.Published));
        Assert.Equal("seat.prices", changed.ChangeKind);
        Assert.Equal("Standard", changed.EntityCode);
        Assert.Equal("test-correlation-id", changed.CorrelationId);
        Assert.Equal(1, pricing.EditionVersionFor(SeatType.Standard));
    }

    [Fact]
    public async Task Requires_a_reason()
    {
        var pricing = CatalogWithStandard(12m, 120m);
        var unitOfWork = new FakeUnitOfWork();

        var result = await SetSeatPricesHandler.Handle(
            new SetSeatPricesCommand("Standard", 20m, 200m, Guid.NewGuid()),
            new FakeSeatPricingRepository(pricing),
            unitOfWork,
            new InMemoryCatalogAuditLog(),
            new FakeCorrelationContext(),
            new CapturingMessageBus(),
            CancellationToken.None
        );

        Assert.Equal("Catalog.ReasonRequired", result.Error.Code);
        Assert.Equal(0, unitOfWork.SaveChangesCallCount);
    }

    [Fact]
    public async Task The_same_price_creates_no_edition_and_announces_nothing()
    {
        var pricing = CatalogWithStandard(12m, 120m);
        var unitOfWork = new FakeUnitOfWork();
        var bus = new CapturingMessageBus();

        var result = await SetSeatPricesHandler.Handle(
            new SetSeatPricesCommand("Standard", 12m, 120m, Guid.NewGuid(), "Same"),
            new FakeSeatPricingRepository(pricing),
            unitOfWork,
            new InMemoryCatalogAuditLog(),
            new FakeCorrelationContext(),
            bus,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        Assert.Empty(pricing.PriceEditions);
        Assert.Equal(0, unitOfWork.SaveChangesCallCount);
        Assert.Empty(bus.Published);
    }

    // V2-F2-L05: un operador queda en la auditoría de plataforma (resumen; el detalle sigue en el catálogo).
    [Fact]
    public async Task Records_operator_audit()
    {
        var bus = new CapturingMessageBus();

        var result = await SetSeatPricesHandler.Handle(
            new SetSeatPricesCommand(
                "Standard",
                MonthlyUsd: 20m,
                YearlyUsd: 200m,
                ActorUserId: OperatorStamps.OperatorId,
                Reason: "Repricing for the 2027 season",
                Operator: OperatorStamps.Operator
            ),
            new FakeSeatPricingRepository(CatalogWithStandard(12m, 120m)),
            new FakeUnitOfWork(),
            new InMemoryCatalogAuditLog(),
            new FakeCorrelationContext(),
            bus,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        var audit = OperatorStamps.SingleAudit(bus.Published);
        Assert.Equal(SubscriptionOperatorAudit.CatalogAction("seat.prices"), audit.Action);
        Assert.Equal("Repricing for the 2027 season", audit.Reason);
        Assert.Contains("Standard", audit.AfterJson);
    }

    [Fact]
    public async Task Office_or_system_actor_is_not_recorded()
    {
        var bus = new CapturingMessageBus();

        await SetSeatPricesHandler.Handle(
            new SetSeatPricesCommand("Standard", 20m, 200m, Guid.NewGuid(), "Repricing"),
            new FakeSeatPricingRepository(CatalogWithStandard(12m, 120m)),
            new FakeUnitOfWork(),
            new InMemoryCatalogAuditLog(),
            new FakeCorrelationContext(),
            bus,
            CancellationToken.None
        );

        OperatorStamps.NoAudit(bus.Published);
    }
}
