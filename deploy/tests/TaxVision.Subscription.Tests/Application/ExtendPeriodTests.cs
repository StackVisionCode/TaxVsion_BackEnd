using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using TaxVision.Subscription.Application.Platform;
using TaxVision.Subscription.Application.Settings;
using TaxVision.Subscription.Application.Subscriptions.DomainEvents;
using TaxVision.Subscription.Application.Subscriptions.Operator;
using TaxVision.Subscription.Domain.Settings;
using TaxVision.Subscription.Domain.Subscriptions;
using TaxVision.Subscription.Domain.Subscriptions.Events;
using TaxVision.Subscription.Tests.TestDoubles;
using Wolverine;

namespace TaxVision.Subscription.Tests.Application;

/// <summary>
/// V2-F6-L17: el operador extiende el período pagado de una oficina con la versión que vio, motivo y un máximo de
/// días que vive en la base. La oficina recibe la nueva fecha por correo.
/// </summary>
public sealed class ExtendPeriodTests
{
    private const string Reason = "Service outage compensation for the office";

    [Fact]
    public async Task Stale_version_conflicts()
    {
        var subscription = Office();
        var end = subscription.CurrentPeriodEndUtc;

        var result = await ExtendAsync(subscription, days: 10, expectedVersion: subscription.Version + 1);

        Assert.Equal("Subscription.VersionConflict", result.Error.Code);
        Assert.Equal(end, subscription.CurrentPeriodEndUtc);
    }

    [Fact]
    public async Task Extends_the_period_and_tells_the_office()
    {
        var subscription = Office();
        var end = subscription.CurrentPeriodEndUtc;
        var bus = new CapturingMessageBus();

        var result = await ExtendAsync(subscription, days: 10, subscription.Version, bus: bus);

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        Assert.Equal(end.AddDays(10), subscription.CurrentPeriodEndUtc);
        Assert.Equal(end.AddDays(10), subscription.NextRenewalAtUtc);
        var audit = OperatorStamps.SingleAudit(bus.Published);
        Assert.Equal(SubscriptionOperatorAudit.PeriodExtended, audit.Action);
        Assert.Equal(Reason, audit.Reason);

        var extended = Assert.Single(subscription.DomainEvents.OfType<SubscriptionPeriodExtendedDomainEvent>());
        var notice = SubscriptionPeriodExtendedDomainEventHandler.Handle(extended, new Envelope());
        Assert.Equal(nameof(SubscriptionChangeReason.PeriodExtended), notice.Reason);
        Assert.Equal(end.AddDays(10), notice.AccessEndsAtUtc);
        Assert.Equal(notice.Status, notice.PreviousStatus);
    }

    [Fact]
    public async Task Days_over_the_maximum_in_the_database_are_rejected()
    {
        var subscription = Office();
        var settings = PlatformCommercialSettings.Seed(DateTime.UtcNow);
        Assert.True(settings.ChangeMaxPeriodExtensionDays(5, Guid.NewGuid(), DateTime.UtcNow).IsSuccess);

        var result = await ExtendAsync(subscription, days: 6, subscription.Version, settings: settings);

        Assert.Equal("Subscription.ExtensionDaysOutOfRange", result.Error.Code);
    }

    [Fact]
    public async Task Requires_a_reason()
    {
        var subscription = Office();

        var result = await ExtendAsync(subscription, days: 3, subscription.Version, reason: "short");

        Assert.Equal("Platform.ReasonInvalid", result.Error.Code);
    }

    [Fact]
    public async Task Not_while_a_renewal_is_awaiting_payment()
    {
        var subscription = Office();
        Assert.True(subscription.BeginRenewal("renewal-in-flight", Guid.Empty, DateTime.UtcNow).IsSuccess);

        var result = await ExtendAsync(subscription, days: 3, subscription.Version);

        Assert.Equal("Subscription.RenewalInProgress", result.Error.Code);
    }

    private static TenantSubscription Office() =>
        AddOnTestCatalog.ActiveSubscription(Guid.NewGuid(), AddOnTestCatalog.PlanWith("starter", ["customers"]));

    private static Task<BuildingBlocks.Results.Result<PeriodExtensionResponse>> ExtendAsync(
        TenantSubscription subscription,
        int days,
        long expectedVersion,
        string reason = Reason,
        PlatformCommercialSettings? settings = null,
        CapturingMessageBus? bus = null
    ) =>
        ExtendSubscriptionPeriodHandler.Handle(
            new ExtendSubscriptionPeriodCommand(
                subscription.TenantId,
                days,
                expectedVersion,
                reason,
                OperatorStamps.OperatorId,
                OperatorStamps.Operator
            ),
            new FakeSubscriptionRepo(subscription),
            new InMemoryCommercialSettings(settings ?? PlatformCommercialSettings.Seed(DateTime.UtcNow)),
            new FakeUnitOfWork(),
            new FakeSubscriptionAuditLogWriter(),
            new FakeCorrelationContext(),
            bus ?? new CapturingMessageBus(),
            CancellationToken.None
        );
}

/// <summary>V2-F6-L17: los topes comerciales viven en la base, sembrados con 90 días y 20 %, y se cambian con motivo.</summary>
public sealed class PlatformCommercialSettingsTests
{
    [Fact]
    public void Seeded_with_the_agreed_defaults()
    {
        var settings = PlatformCommercialSettings.Seed(DateTime.UtcNow);

        Assert.Equal(90, settings.MaxPeriodExtensionDays);
        Assert.Equal(20, settings.SalesDiscountCapPercent);
    }

    [Fact]
    public void Out_of_range_values_are_rejected()
    {
        var settings = PlatformCommercialSettings.Seed(DateTime.UtcNow);

        Assert.True(settings.ChangeMaxPeriodExtensionDays(0, Guid.Empty, DateTime.UtcNow).IsFailure);
        Assert.True(settings.ChangeSalesDiscountCapPercent(101, Guid.Empty, DateTime.UtcNow).IsFailure);
        Assert.Equal(90, settings.MaxPeriodExtensionDays);
        Assert.Equal(20, settings.SalesDiscountCapPercent);
    }

    [Fact]
    public async Task Changing_a_cap_requires_a_reason_and_is_audited()
    {
        var settings = PlatformCommercialSettings.Seed(DateTime.UtcNow);
        var catalogAudit = new InMemoryCatalogAuditLog();
        var bus = new CapturingMessageBus();

        var missing = await ChangeCapAsync(settings, 25, "short", catalogAudit, bus);
        var changed = await ChangeCapAsync(settings, 25, "Sales team can offer more this quarter", catalogAudit, bus);

        Assert.Equal("Platform.ReasonInvalid", missing.Error.Code);
        Assert.True(changed.IsSuccess, changed.IsFailure ? changed.Error.Code : null);
        Assert.Equal(25, settings.SalesDiscountCapPercent);
        Assert.Single(catalogAudit.Entries);
        Assert.Equal(
            SubscriptionOperatorAudit.CommercialSettingsChanged,
            OperatorStamps.SingleAudit(bus.Published).Action
        );
    }

    private static Task<BuildingBlocks.Results.Result<CommercialSettingsResponse>> ChangeCapAsync(
        PlatformCommercialSettings settings,
        int percent,
        string reason,
        InMemoryCatalogAuditLog audit,
        CapturingMessageBus bus
    ) =>
        ChangeSalesDiscountCapHandler.Handle(
            new ChangeSalesDiscountCapCommand(percent, reason, OperatorStamps.OperatorId, OperatorStamps.Operator),
            new InMemoryCommercialSettings(settings),
            new FakeUnitOfWork(),
            audit,
            new FakeCorrelationContext(),
            bus,
            CancellationToken.None
        );
}
