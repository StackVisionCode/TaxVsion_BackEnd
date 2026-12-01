using BuildingBlocks.Common;
using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using BuildingBlocks.Persistence;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Sessions.Commands;
using TaxVision.Auth.Application.Subscriptions.IntegrationEvents;
using TaxVision.Auth.Domain.Tenants;

namespace TaxVision.Auth.Tests.Subscriptions;

/// <summary>
/// Projects the tenant's plan limits from the Subscription entitlements event. The seat cap
/// (<c>TenantPlanLimits.MaxUsers</c>) must come from <c>MaxStaffUsers</c> (effective = plan included +
/// purchased staff seats) and, for an old message that lacks it, fall back to the plan's included
/// <c>seats.max</c> — NEVER to <c>SeatCount</c> (which starts at 0 and blocked every invite: the bug this
/// consumer fix resolves).
/// </summary>
public sealed class TenantEntitlementsChangedConsumerTests
{
    private static TenantEntitlementsChangedIntegrationEvent Event(
        int? maxStaffUsers,
        int seatCount,
        string seatsMax
    ) =>
        new()
        {
            TenantId = Guid.NewGuid(),
            RevisionNumber = 1,
            ChangedKeys = [],
            PlanCode = "PRO",
            SubscriptionStatus = "Active",
            SeatCount = seatCount,
            AvailableSeatCount = 0,
            MaxStaffUsers = maxStaffUsers,
            EntitlementValues = new Dictionary<string, string> { ["seats.max"] = seatsMax },
            CorrelationId = "test-correlation",
        };

    private static async Task<int> ProjectedMaxUsersAsync(TenantEntitlementsChangedIntegrationEvent evt)
    {
        var store = new FakeTenantPlanLimitsStore();
        await TenantEntitlementsChangedConsumer.Handle(
            evt,
            store,
            new FakeUnitOfWork(),
            new FakeCorrelationContext(),
            CancellationToken.None
        );
        return store.Stored!.MaxUsers;
    }

    [Fact]
    public async Task Uses_MaxStaffUsers_when_present()
    {
        // Pro includes 10, tenant bought 2 extra staff seats -> effective 12.
        Assert.Equal(12, await ProjectedMaxUsersAsync(Event(maxStaffUsers: 12, seatCount: 0, seatsMax: "10")));
    }

    [Fact]
    public async Task Falls_back_to_included_seats_max_when_MaxStaffUsers_is_absent()
    {
        // Old message (no MaxStaffUsers) with SeatCount 0 must NOT block: fall back to seats.max = 10.
        Assert.Equal(10, await ProjectedMaxUsersAsync(Event(maxStaffUsers: null, seatCount: 0, seatsMax: "10")));
    }

    [Fact]
    public async Task Never_projects_the_raw_SeatCount()
    {
        // Even with a non-zero SeatCount, the absent-MaxStaffUsers path uses seats.max, not SeatCount.
        Assert.Equal(10, await ProjectedMaxUsersAsync(Event(maxStaffUsers: null, seatCount: 5, seatsMax: "10")));
    }

    // Inv. 08 F4: el cupo de clientes con acceso se proyecta; ilimitado o sin dato = sin tope.
    [Theory]
    [InlineData("150", 150)]
    [InlineData("1000", 1000)]
    [InlineData("unlimited", null)]
    [InlineData(null, null)]
    public async Task Projects_the_clients_with_access_limit(string? value, int? expected)
    {
        var values = new Dictionary<string, string> { ["seats.max"] = "3" };
        if (value is not null)
            values["clients.max_portal_accounts"] = value;
        var store = new FakeTenantPlanLimitsStore();

        await TenantEntitlementsChangedConsumer.Handle(
            Event(maxStaffUsers: 3, seatCount: 0, seatsMax: "3") with
            {
                EntitlementValues = values,
            },
            store,
            new FakeUnitOfWork(),
            new FakeCorrelationContext(),
            CancellationToken.None
        );

        Assert.Equal(expected, store.Stored!.MaxPortalAccounts);
    }

    // Análisis 2026-11-11: sin guard de revisión, un evento que llega tarde bajaba los límites a un valor viejo.
    [Fact]
    public async Task An_older_revision_never_lowers_the_limits()
    {
        var store = new FakeTenantPlanLimitsStore();
        var newer = Event(maxStaffUsers: 10, seatCount: 0, seatsMax: "10") with { RevisionNumber = 5 };
        var older = newer with { RevisionNumber = 3, MaxStaffUsers = 2, PlanCode = "OLD" };

        await HandleAsync(newer, store);
        await HandleAsync(older, store);

        Assert.Equal(10, store.Stored!.MaxUsers);
        Assert.Equal("PRO", store.Stored.PlanCode);
        Assert.Equal(5, store.Stored.LastEntitlementsRevision);
    }

    [Fact]
    public async Task The_same_revision_is_applied_again_idempotently()
    {
        var store = new FakeTenantPlanLimitsStore();
        var evt = Event(maxStaffUsers: 10, seatCount: 0, seatsMax: "10") with { RevisionNumber = 5 };

        await HandleAsync(evt, store);
        await HandleAsync(evt with { MaxStaffUsers = 12 }, store);

        Assert.Equal(12, store.Stored!.MaxUsers);
    }

    // Inv. 05 A1: las tres claves access.* con su fecha de pérdida; la facturación manda.
    private static readonly DateTime LostOn = new(2026, 11, 30, 10, 0, 0, DateTimeKind.Utc);

    private static TenantEntitlementsChangedIntegrationEvent AccessEvent(
        long revision,
        string? portal,
        string? mobile,
        string? crmMobile = null,
        string status = "Active",
        bool? grantsAccess = true
    )
    {
        var values = new Dictionary<string, string> { ["seats.max"] = "10" };
        if (portal is not null)
            values["access.client_portal"] = portal;
        if (mobile is not null)
            values["access.client_mobile"] = mobile;
        if (crmMobile is not null)
            values["access.crm_mobile"] = crmMobile;
        return Event(maxStaffUsers: 10, seatCount: 0, seatsMax: "10") with
        {
            TenantId = SameTenant,
            RevisionNumber = revision,
            SubscriptionStatus = status,
            GrantsAccess = grantsAccess,
            OccurredOn = LostOn,
            EntitlementValues = values,
        };
    }

    private static readonly Guid SameTenant = Guid.NewGuid();

    [Fact]
    public async Task The_three_access_keys_are_projected()
    {
        var store = new FakeTenantPlanLimitsStore();

        await HandleAsync(AccessEvent(1, "True", "True", "False"), store);

        Assert.True(store.Stored!.ClientPortalAccess);
        Assert.True(store.Stored.ClientMobileAccess);
        Assert.False(store.Stored.CrmMobileAccess);
    }

    [Fact]
    public async Task Losing_the_app_dates_the_loss_with_the_event_and_regaining_it_clears_it()
    {
        var store = new FakeTenantPlanLimitsStore();
        await HandleAsync(AccessEvent(1, "True", "True"), store);

        await HandleAsync(AccessEvent(2, "True", "False"), store);
        Assert.Equal(LostOn, store.Stored!.ClientMobileAccessLostAtUtc);

        await HandleAsync(AccessEvent(3, "True", "True"), store);
        Assert.Null(store.Stored.ClientMobileAccessLostAtUtc);
    }

    [Fact]
    public async Task An_older_revision_does_not_touch_the_access_columns()
    {
        var store = new FakeTenantPlanLimitsStore();
        await HandleAsync(AccessEvent(5, "True", "True"), store);

        await HandleAsync(AccessEvent(4, "False", "False"), store);

        Assert.True(store.Stored!.ClientPortalAccess);
        Assert.True(store.Stored.ClientMobileAccess);
    }

    [Theory]
    [InlineData("Suspended", null)]
    [InlineData("Active", false)]
    public async Task A_subscription_without_access_is_not_a_commercial_loss(string status, bool? grantsAccess)
    {
        var store = new FakeTenantPlanLimitsStore();
        await HandleAsync(AccessEvent(1, "True", "True"), store);

        await HandleAsync(AccessEvent(2, "False", "False", status: status, grantsAccess: grantsAccess), store);

        Assert.True(store.Stored!.ClientPortalAccess);
        Assert.Null(store.Stored.ClientMobileAccessLostAtUtc);
    }

    [Fact]
    public async Task Losing_the_portal_cascades_the_session_cut_and_losing_the_app_waits_for_the_grace()
    {
        var store = new FakeTenantPlanLimitsStore();
        await HandleAsync(AccessEvent(1, "True", "True"), store);

        var messages = await TenantEntitlementsChangedConsumer.Handle(
            AccessEvent(2, "False", "False"),
            store,
            new FakeUnitOfWork(),
            new FakeCorrelationContext(),
            CancellationToken.None
        );

        var cut = Assert.Single(messages.OfType<RevokeApplicationSessionsCommand>());
        Assert.Equal(SameTenant, cut.TenantId);
        Assert.Equal(TaxVision.Auth.Domain.Tenants.ClientApplication.ClientPortal, cut.Application);
    }

    private static Task HandleAsync(TenantEntitlementsChangedIntegrationEvent evt, FakeTenantPlanLimitsStore store) =>
        TenantEntitlementsChangedConsumer.Handle(
            evt,
            store,
            new FakeUnitOfWork(),
            new FakeCorrelationContext(),
            CancellationToken.None
        );

    private sealed class FakeTenantPlanLimitsStore : ITenantPlanLimitsStore
    {
        public TenantPlanLimits? Stored { get; private set; }

        public Task<TenantPlanLimits?> GetAsync(Guid tenantId, CancellationToken ct = default) =>
            Task.FromResult(Stored);

        public Task AddAsync(TenantPlanLimits limits, CancellationToken ct = default)
        {
            Stored = limits;
            return Task.CompletedTask;
        }
    }

    private sealed class FakeUnitOfWork : IUnitOfWork
    {
        public Task<int> SaveChangesAsync(CancellationToken ct = default) => Task.FromResult(1);
    }

    private sealed class FakeCorrelationContext : ICorrelationContext
    {
        public string CorrelationId => "test-correlation";

        public void Set(string correlationId) { }

        public IDisposable Push(string correlationId) => new NoopScope();

        private sealed class NoopScope : IDisposable
        {
            public void Dispose() { }
        }
    }
}
