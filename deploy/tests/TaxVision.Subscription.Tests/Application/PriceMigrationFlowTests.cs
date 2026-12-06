using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using TaxVision.Subscription.Application.Catalog.PriceMigrations;
using TaxVision.Subscription.Application.Platform;
using TaxVision.Subscription.Domain.Migrations;
using TaxVision.Subscription.Domain.Pricing;
using TaxVision.Subscription.Domain.Seats;
using TaxVision.Subscription.Domain.ValueObjects;
using TaxVision.Subscription.Tests.Domain;
using TaxVision.Subscription.Tests.TestDoubles;

namespace TaxVision.Subscription.Tests.Application;

// PRC-01 de punta a punta sin base: vista previa con token, inicio con motivo, una oficina por paso, efectivo en la
// próxima renovación con al menos 30 días de aviso, y un evento por oficina. Quien ya pagó el período no cambia.
public sealed class PriceMigrationFlowTests
{
    private static readonly DateTime Now = new(2026, 11, 29, 12, 0, 0, DateTimeKind.Utc);
    private static readonly Guid Admin = Guid.NewGuid();

    [Fact]
    public async Task The_preview_lists_each_office_with_its_amounts_and_first_renewal_after_the_notice()
    {
        var s = SeatScenario();

        var preview = await s.Planner().PreviewAsync(PriceConceptKind.Seat, "Standard", 30, Now, default);

        Assert.True(preview.IsSuccess, preview.IsFailure ? preview.Error.Code : null);
        Assert.Equal(2, preview.Value.ToEditionVersion);
        var monthly = preview.Value.Offices.Single(office => office.TenantId == s.MonthlyOffice);
        Assert.Equal(
            (2, "Monthly", 2_400L, 3_000L),
            (monthly.Units, monthly.Cycle, monthly.CurrentAmountCents, monthly.NewAmountCents)
        );
        // Renueva en 10 días: esa renovación ya está pagada con el aviso corto, así que entra en la siguiente.
        Assert.Equal(Now.AddDays(10).AddMonths(1), monthly.EffectiveAtUtc);
        var yearly = preview.Value.Offices.Single(office => office.TenantId == s.YearlyOffice);
        Assert.Equal(Now.AddDays(200), yearly.EffectiveAtUtc);
        Assert.Equal((12_000L, 15_000L), (yearly.CurrentAmountCents, yearly.NewAmountCents));
        Assert.False(string.IsNullOrWhiteSpace(preview.Value.PreviewToken));
    }

    [Fact]
    public async Task Less_than_thirty_days_of_notice_is_refused()
    {
        var s = SeatScenario();

        var preview = await s.Planner().PreviewAsync(PriceConceptKind.Seat, "Standard", 10, Now, default);

        Assert.Equal("Migration.NoticeTooShort", preview.Error.Code);
    }

    [Fact]
    public async Task Starting_requires_the_preview_token_and_a_reason()
    {
        var s = SeatScenario();
        var preview = await s.Planner().PreviewAsync(PriceConceptKind.Seat, "Standard", 30, Now, default);

        var withoutReason = await Start(s, preview.Value.PreviewToken, reason: null);
        var started = await Start(s, preview.Value.PreviewToken, reason: "Yearly price review");

        Assert.Equal("Catalog.ReasonRequired", withoutReason.Error.Code);
        Assert.True(started.IsSuccess, started.IsFailure ? started.Error.Code : null);
        var migration = Assert.Single(s.Migrations.Migrations);
        Assert.Equal(2, migration.PendingTenantIds().Count);
        Assert.Equal("Yearly price review", migration.Reason);
    }

    // V2-F2-L05: un operador que la inicia queda en la auditoría de plataforma con su motivo.
    [Fact]
    public async Task StartPriceMigrationHandler_records_operator_audit()
    {
        var s = SeatScenario();
        var preview = await s.Planner().PreviewAsync(PriceConceptKind.Seat, "Standard", 30, Now, default);
        var bus = new CapturingMessageBus();

        var started = await StartPriceMigrationHandler.Handle(
            new StartPriceMigrationCommand(
                PriceConceptKind.Seat,
                "Standard",
                30,
                "Yearly price review",
                preview.Value.PreviewToken,
                OperatorStamps.OperatorId,
                OperatorStamps.Operator
            ),
            s.Planner(),
            s.Migrations,
            new FakeUnitOfWork(),
            new InMemoryCatalogAuditLog(),
            new FakeCorrelationContext(),
            bus,
            default
        );

        Assert.True(started.IsSuccess, started.IsFailure ? started.Error.Code : null);
        var audit = OperatorStamps.SingleAudit(bus.Published);
        Assert.Equal(SubscriptionOperatorAudit.CatalogAction("price_migration.started"), audit.Action);
        Assert.Equal("Yearly price review", audit.Reason);
    }

    [Fact]
    public void Each_office_is_scheduled_for_its_next_renewal_and_announced_once()
    {
        var s = SeatScenario();
        var migration = s.Migration();
        var seats = s.Holdings.Seats.Where(seat => seat.TenantId == s.MonthlyOffice).ToList();

        var notice = PriceMigrationSteps.ApplyToOffice(migration, s.MonthlyOffice, seats, s.Target, "corr-9", Now);

        var announced = Assert.IsType<SubscriptionPriceChangeScheduledIntegrationEvent>(notice);
        Assert.Equal(s.MonthlyOffice, announced.TenantId);
        Assert.Equal("Seat", announced.ConceptKind);
        Assert.Equal("Standard", announced.ConceptCode);
        Assert.Equal("Standard seat", announced.ConceptName);
        Assert.Equal("Monthly", announced.BillingCycle);
        Assert.Equal(
            (2_400L, 3_000L, "USD", 2),
            (announced.CurrentAmountCents, announced.NewAmountCents, announced.Currency, announced.Quantity)
        );
        Assert.Equal(Now.AddDays(10).AddMonths(1), announced.EffectiveAtUtc);
        Assert.Equal(migration.Id, announced.MigrationId);
        Assert.Equal("corr-9", announced.CorrelationId);
        Assert.NotEqual(Guid.Empty, announced.EventId);
        Assert.All(seats, seat => Assert.Equal(12m, seat.UnitPrice.Amount));
        Assert.Equal(
            SubscriberMigrationOutcome.Scheduled,
            migration.Offices.Single(o => o.TenantId == s.MonthlyOffice).Outcome
        );

        // Repetir la pasada no vuelve a avisar.
        Assert.Null(PriceMigrationSteps.ApplyToOffice(migration, s.MonthlyOffice, seats, s.Target, "corr-9", Now));
    }

    [Fact]
    public void The_period_already_paid_keeps_its_price_and_the_next_renewal_charges_the_new_one()
    {
        var s = SeatScenario();
        var migration = s.Migration();
        var seat = s.Holdings.Seats.First(seat => seat.TenantId == s.MonthlyOffice);
        PriceMigrationSteps.ApplyToOffice(migration, s.MonthlyOffice, [seat], s.Target, "corr", Now);

        var periodEnd = seat.CurrentPeriodEndUtc!.Value;
        Assert.True(seat.BeginRenewal("r1", periodEnd.AddMonths(1), Guid.Empty, Now).IsSuccess);
        Assert.Equal(12m, seat.UnitPrice.Amount);
        seat.CompleteRenewal(seat.Renewals.Single().Id, "pay-1", Guid.Empty, Now);

        Assert.True(seat.BeginRenewal("r2", periodEnd.AddMonths(2), Guid.Empty, Now).IsSuccess);
        Assert.Equal(15m, seat.UnitPrice.Amount);
        Assert.Equal(s.Target.Id, seat.ContractedPrice.EditionId);
        Assert.Null(seat.ScheduledPriceAtUtc);
    }

    [Fact]
    public void A_price_change_cannot_start_inside_the_period_already_paid()
    {
        var s = SeatScenario();
        var seat = s.Holdings.Seats.First(seat => seat.TenantId == s.MonthlyOffice);

        var scheduled = seat.SchedulePriceChange(
            s.Target.ContractedPriceFor(1),
            Now.AddDays(5),
            Guid.NewGuid(),
            Admin,
            Now
        );

        Assert.Equal("Seat.PriceChangeInsidePaidPeriod", scheduled.Error.Code);
    }

    [Fact]
    public void Cancelling_unschedules_the_offices_that_did_not_renew_yet()
    {
        var s = SeatScenario();
        var migration = s.Migration();
        var seats = s.Holdings.Seats.Where(seat => seat.TenantId == s.MonthlyOffice).ToList();
        PriceMigrationSteps.ApplyToOffice(migration, s.MonthlyOffice, seats, s.Target, "corr", Now);
        migration.Cancel(Admin, "Changed our mind", Now);

        PriceMigrationSteps.UnscheduleOffice(migration, s.MonthlyOffice, seats, Now);

        Assert.All(seats, seat => Assert.Null(seat.ScheduledPriceAtUtc));
        Assert.Equal(
            SubscriberMigrationOutcome.Unscheduled,
            migration.Offices.Single(o => o.TenantId == s.MonthlyOffice).Outcome
        );
    }

    [Fact]
    public async Task An_add_on_migration_uses_the_tier_of_each_office_quantity()
    {
        var definition = AddOnPriceEditionTests.Published(
            (BillingCycle.Monthly, 1, null, 10m),
            (BillingCycle.Yearly, 1, null, 100m)
        );
        var holdings = new FakePriceHoldingsAcrossTenants();
        var office = Guid.NewGuid();
        var addOn = PricedHoldings.AddOn(definition, 10m, BillingCycle.Monthly, Now.AddDays(-5), office, quantity: 3);
        holdings.AddOns.Add(addOn);
        definition.RevisePrices(Usd(15m), Usd(150m), "Repricing", Admin, Now);
        var planner = new PriceMigrationPlanner(
            new FakeAddOnDefinitionRepository(definition),
            new FakeSeatPricingRepository(null),
            holdings
        );

        var preview = await planner.PreviewAsync(PriceConceptKind.AddOn, definition.Id.ToString(), 30, Now, default);

        Assert.True(preview.IsSuccess, preview.IsFailure ? preview.Error.Code : null);
        var row = Assert.Single(preview.Value.Offices);
        Assert.Equal((3, 3_000L, 4_500L), (row.Units, row.CurrentAmountCents, row.NewAmountCents));
        Assert.Equal(addOn.CurrentPeriodEndUtc.AddMonths(1), row.EffectiveAtUtc);
    }

    private static Task<BuildingBlocks.Results.Result<Guid>> Start(Scenario s, string token, string? reason) =>
        StartPriceMigrationHandler.Handle(
            new StartPriceMigrationCommand(PriceConceptKind.Seat, "Standard", 30, reason, token, Admin),
            s.Planner(),
            s.Migrations,
            new FakeUnitOfWork(),
            new InMemoryCatalogAuditLog(),
            new FakeCorrelationContext(),
            new CapturingMessageBus(),
            default
        );

    private static Money Usd(decimal amount) => Money.Create(amount, "USD").Value;

    private static Scenario SeatScenario()
    {
        var pricing = SeatPricing.Seed(Guid.NewGuid(), Now);
        pricing.ReviseTypePrices(SeatType.Standard, Usd(12m), Usd(120m), "Initial", Admin, Now.AddMonths(-6));
        var holdings = new FakePriceHoldingsAcrossTenants();
        var monthlyOffice = Guid.NewGuid();
        var yearlyOffice = Guid.NewGuid();
        holdings.Seats.Add(
            PricedHoldings.Seat(
                pricing,
                SeatType.Standard,
                BillingCycle.Monthly,
                Now.AddDays(-20),
                Now.AddDays(10),
                monthlyOffice
            )
        );
        holdings.Seats.Add(
            PricedHoldings.Seat(
                pricing,
                SeatType.Standard,
                BillingCycle.Monthly,
                Now.AddDays(-20),
                Now.AddDays(10),
                monthlyOffice
            )
        );
        holdings.Seats.Add(
            PricedHoldings.Seat(
                pricing,
                SeatType.Standard,
                BillingCycle.Yearly,
                Now.AddDays(-165),
                Now.AddDays(200),
                yearlyOffice
            )
        );
        pricing.ReviseTypePrices(SeatType.Standard, Usd(15m), Usd(150m), "Repricing", Admin, Now);
        return new Scenario(pricing, holdings, monthlyOffice, yearlyOffice);
    }

    private sealed class Scenario(
        SeatPricing pricing,
        FakePriceHoldingsAcrossTenants holdings,
        Guid monthlyOffice,
        Guid yearlyOffice
    )
    {
        public SeatPricing Pricing { get; } = pricing;
        public FakePriceHoldingsAcrossTenants Holdings { get; } = holdings;
        public Guid MonthlyOffice { get; } = monthlyOffice;
        public Guid YearlyOffice { get; } = yearlyOffice;
        public InMemoryPriceMigrationRepo Migrations { get; } = new();

        public SeatPriceEdition Target => Pricing.PriceEditions.Single(edition => edition.Version == 2);

        public PriceMigrationPlanner Planner() =>
            new(new FakeAddOnDefinitionRepository(), new FakeSeatPricingRepository(Pricing), Holdings);

        public PriceMigration Migration() =>
            PriceMigration
                .Start(
                    PriceConceptKind.Seat,
                    Pricing.Id,
                    "Standard",
                    "Standard seat",
                    Target.Id,
                    Target.Version,
                    30,
                    "Price review",
                    Admin,
                    [
                        new PriceMigrationOfficePlan(MonthlyOffice, null),
                        new PriceMigrationOfficePlan(YearlyOffice, null),
                    ],
                    Now
                )
                .Value;
    }
}
