using BuildingBlocks.Results;
using TaxVision.Subscription.Application.Subscriptions.Discounts;
using TaxVision.Subscription.Domain.Plans;
using TaxVision.Subscription.Domain.Settings;
using TaxVision.Subscription.Domain.Subscriptions;
using TaxVision.Subscription.Domain.ValueObjects;
using TaxVision.Subscription.Tests.TestDoubles;
using static TaxVision.Subscription.Tests.Application.SubscriptionDiscountAdminTests;

namespace TaxVision.Subscription.Tests.Application;

/// <summary>
/// V2-F6-L13: ventas da descuentos hasta el tope guardado en la base (20 % al sembrar); por encima hace falta
/// <c>platform.pricing.publish</c> (Finanzas). Un monto fijo se mide contra el precio base de la oficina.
/// </summary>
public sealed class DiscountTests
{
    private static readonly Guid Actor = Guid.Parse("70000000-0000-0000-0000-000000000002");

    [Fact]
    public async Task Above_sales_limit_requires_finance()
    {
        var sales = new Fixture();
        var finance = new Fixture();

        var refused = await sales.GrantAsync(percent: 2_500, canExceedCap: false);
        var granted = await finance.GrantAsync(percent: 2_500, canExceedCap: true);

        Assert.Equal(PlatformCommercialSettings.AboveSalesDiscountCapCode, refused.Error.Code);
        Assert.Empty(sales.Subscription.Discounts);
        Assert.Equal(0, sales.UnitOfWork.Saves);
        Assert.True(granted.IsSuccess, granted.IsFailure ? granted.Error.Code : null);
    }

    [Fact]
    public async Task The_cap_comes_from_the_commercial_settings()
    {
        var f = new Fixture();
        Assert.True(f.Settings.ChangeSalesDiscountCapPercent(30, Actor, DateTime.UtcNow).IsSuccess);

        var atCap = await f.GrantAsync(percent: 3_000, canExceedCap: false);

        Assert.True(atCap.IsSuccess, atCap.IsFailure ? atCap.Error.Code : null);
    }

    [Fact]
    public async Task A_fixed_amount_is_measured_against_the_base_price()
    {
        // Base mensual de 100 USD: 30 USD es 30 %, por encima del 20 %; 15 USD cabe.
        var above = await new Fixture().GrantAsync(amountCents: 3_000, canExceedCap: false);
        var within = await new Fixture().GrantAsync(amountCents: 1_500, canExceedCap: false);

        Assert.Equal(PlatformCommercialSettings.AboveSalesDiscountCapCode, above.Error.Code);
        Assert.True(within.IsSuccess, within.IsFailure ? within.Error.Code : null);
    }

    private sealed class Fixture
    {
        public Fixture()
        {
            var now = DateTime.UtcNow;
            Plan = SubscriptionPlan
                .Create(PlanCode.Create("pro").Value, "pro", "pro plan", PlanTier.Starter, Guid.Empty, now)
                .Value;
            var version = SubscriptionPlanVersion.Create(Plan.Id, 1, 14, [BillingCycle.Monthly]).Value;
            version.AddPriceTier(
                PlanPriceTier.Create(version.Id, BillingCycle.Monthly, 1, null, Money.Create(100m, "USD").Value).Value
            );
            Plan.AddVersion(version, Guid.Empty, now);
            Plan.PublishVersion(version.Id, now, Guid.Empty, now);
            Subscription = TenantSubscription
                .ActivateImmediately(
                    Guid.NewGuid(),
                    Plan,
                    version,
                    BillingCycle.Monthly,
                    now,
                    now.AddMonths(1),
                    Guid.Empty,
                    now
                )
                .Value;
        }

        public SubscriptionPlan Plan { get; }
        public TenantSubscription Subscription { get; }
        public PlatformCommercialSettings Settings { get; } = PlatformCommercialSettings.Seed(DateTime.UtcNow);
        public CountingUnitOfWork UnitOfWork { get; } = new();

        public Task<Result<SubscriptionDiscountView>> GrantAsync(
            int? percent = null,
            long? amountCents = null,
            bool canExceedCap = false
        ) =>
            GrantSubscriptionDiscountHandler.Handle(
                new GrantSubscriptionDiscountCommand(
                    Subscription.TenantId,
                    percent,
                    amountCents,
                    amountCents is null ? null : "USD",
                    DiscountDuration.Forever,
                    null,
                    DiscountAppliesTo.Base,
                    "Retention deal",
                    false,
                    Actor,
                    CanExceedSalesDiscountCap: canExceedCap
                ),
                new SingleSubscriptionRepository(Subscription),
                new InMemoryCommercialSettings(Settings),
                new InMemoryPlanRepo(Plan),
                UnitOfWork,
                new RecordingAudit(),
                new FixedCorrelation(),
                new CapturingMessageBus(),
                CancellationToken.None
            );
    }
}
