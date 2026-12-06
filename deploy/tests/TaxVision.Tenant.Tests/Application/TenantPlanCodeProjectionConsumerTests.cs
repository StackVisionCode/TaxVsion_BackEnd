using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using BuildingBlocks.RateLimiting;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Tenant.Application.RateLimiting.Abstractions;
using TaxVision.Tenant.Application.RateLimiting.Consumers;
using TaxVision.Tenant.Domain.RateLimiting;
using TaxVision.Tenant.Tests.TestSupport;

namespace TaxVision.Tenant.Tests.Application;

/// <summary>V2-F5-L03: la proyección local guarda el estado comercial y la retención de cobro, idempotente por revisión.</summary>
public sealed class TenantPlanCodeProjectionConsumerTests
{
    private static readonly Guid TenantId = Guid.Parse("c1d2e3f4-0a1b-4c2d-8e3f-405162738495");
    private static readonly DateTime HeldAt = new(2026, 12, 1, 9, 30, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Applies_commercial_status_and_billing_hold()
    {
        var repository = new OneProjectionRepository();

        await HandleAsync(repository, Event(3, "PastDue", isBillingHeld: true, heldAtUtc: HeldAt));

        var projection = repository.Stored!;
        Assert.Equal("pro", projection.PlanCode);
        Assert.Equal("PastDue", projection.SubscriptionStatus);
        Assert.Equal(HeldAt, projection.BillingHeldAtUtc);
    }

    [Fact]
    public async Task Older_revision_is_ignored()
    {
        var repository = new OneProjectionRepository();
        await HandleAsync(repository, Event(5, "Active", isBillingHeld: false, heldAtUtc: null));

        await HandleAsync(repository, Event(4, "Suspended", isBillingHeld: true, heldAtUtc: HeldAt));

        Assert.Equal("Active", repository.Stored!.SubscriptionStatus);
        Assert.Null(repository.Stored.BillingHeldAtUtc);
        Assert.Equal(5, repository.Stored.RevisionNumber);
    }

    [Fact]
    public async Task Replay_of_the_same_revision_changes_nothing()
    {
        var repository = new OneProjectionRepository();
        var evt = Event(2, "Active", isBillingHeld: true, heldAtUtc: HeldAt);
        await HandleAsync(repository, evt);

        await HandleAsync(repository, evt);

        Assert.Equal(HeldAt, repository.Stored!.BillingHeldAtUtc);
        Assert.Equal("Active", repository.Stored.SubscriptionStatus);
    }

    // Un publicador viejo no manda la retención: se conserva la que había.
    [Fact]
    public async Task Event_without_hold_keeps_the_previous_hold()
    {
        var repository = new OneProjectionRepository();
        await HandleAsync(repository, Event(1, "Active", isBillingHeld: true, heldAtUtc: HeldAt));

        await HandleAsync(repository, Event(2, "Active", isBillingHeld: null, heldAtUtc: null));

        Assert.Equal(HeldAt, repository.Stored!.BillingHeldAtUtc);
    }

    private static Task HandleAsync(
        OneProjectionRepository repository,
        TenantEntitlementsChangedIntegrationEvent evt
    ) =>
        TenantPlanCodeProjectionConsumer.Handle(
            evt,
            repository,
            new NoopPlanCodeCache(),
            new CountingUnitOfWork(),
            new NoopCorrelationContext(),
            NullLogger<TenantPlanCodeProjection>.Instance,
            CancellationToken.None
        );

    private static TenantEntitlementsChangedIntegrationEvent Event(
        long revision,
        string status,
        bool? isBillingHeld,
        DateTime? heldAtUtc
    ) =>
        new()
        {
            TenantId = TenantId,
            RevisionNumber = revision,
            ChangedKeys = [],
            PlanCode = "pro",
            SubscriptionStatus = status,
            SeatCount = 3,
            AvailableSeatCount = 1,
            EntitlementValues = new Dictionary<string, string>(),
            IsBillingHeld = isBillingHeld,
            BillingHeldAtUtc = heldAtUtc,
        };

    private sealed class OneProjectionRepository : ITenantPlanCodeProjectionRepository
    {
        public TenantPlanCodeProjection? Stored { get; private set; }

        public Task<TenantPlanCodeProjection?> GetAsync(Guid tenantId, CancellationToken ct = default) =>
            Task.FromResult(Stored?.TenantId == tenantId ? Stored : null);

        public Task AddAsync(TenantPlanCodeProjection projection, CancellationToken ct = default)
        {
            Stored = projection;
            return Task.CompletedTask;
        }
    }

    private sealed class NoopPlanCodeCache : ITenantPlanCodeCacheInvalidator
    {
        public Task InvalidateAsync(Guid tenantId, CancellationToken ct = default) => Task.CompletedTask;
    }
}
