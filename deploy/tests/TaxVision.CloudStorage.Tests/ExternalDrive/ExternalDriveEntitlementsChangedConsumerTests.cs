using BuildingBlocks.Messaging.CloudStorageIntegrationEvents;
using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using Microsoft.EntityFrameworkCore;
using TaxVision.CloudStorage.Application.Providers;
using TaxVision.CloudStorage.Domain.Providers;
using TaxVision.CloudStorage.Infrastructure.Persistence;
using TaxVision.CloudStorage.Infrastructure.Persistence.Repositories;
using TaxVision.CloudStorage.Tests.Application;

namespace TaxVision.CloudStorage.Tests.ExternalDrive;

/// <summary>
/// El cambio de derechos decide External Drive: perderlo (feature en falso o <c>GrantsAccess = false</c>) suspende
/// las conexiones Active y avisa; recuperarlo dentro de la gracia las reactiva sin OAuth. Idempotente por revisión.
/// </summary>
public sealed class ExternalDriveEntitlementsChangedConsumerTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly DateTime Now = new(2026, 12, 1, 9, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Losing_access_suspends_active_connections_and_tells_the_admins_after_saving()
    {
        await using var db = ExternalDriveTestKit.NewDb();
        var connection = await ExternalDriveTestKit.ConnectAsync(db, Tenant);
        var bus = new FakeMessageBus { OnPublish = _ => Assert.False(HasPendingChanges(db)) };

        await Handle(db, bus, Event(1, featureValue: "True", grantsAccess: false));

        Assert.Equal(CloudConnectionState.Suspended, connection.State);
        Assert.Equal(CloudConnectionStateReason.SubscriptionSuspended, connection.StateReason);
        var notice = Assert.IsType<CloudConnectionStateChangedIntegrationEvent>(Assert.Single(bus.Published));
        Assert.Equal("Suspended", notice.Notice);
        Assert.Equal(Tenant, notice.TenantId);
        Assert.False(await ExternalDriveTestKit.Entitlement(db).IsEntitledAsync(Tenant, CancellationToken.None));
    }

    [Fact]
    public async Task A_plan_without_the_feature_suspends_with_entitlement_lost()
    {
        await using var db = ExternalDriveTestKit.NewDb();
        var connection = await ExternalDriveTestKit.ConnectAsync(db, Tenant);

        await Handle(db, new FakeMessageBus(), Event(1, featureValue: "False", grantsAccess: true));

        Assert.Equal(CloudConnectionStateReason.EntitlementLost, connection.StateReason);
    }

    [Fact]
    public async Task Recovering_the_feature_inside_the_grace_reactivates_without_oauth()
    {
        await using var db = ExternalDriveTestKit.NewDb();
        var connection = await ExternalDriveTestKit.ConnectAsync(db, Tenant);
        await Handle(db, new FakeMessageBus(), Event(1, featureValue: "False", grantsAccess: true));

        await Handle(db, new FakeMessageBus(), Event(2, featureValue: "True", grantsAccess: true));

        Assert.Equal(CloudConnectionState.Active, connection.State);
        Assert.Equal("refresh-token", connection.ProtectedRefreshToken);
        Assert.True(await ExternalDriveTestKit.Entitlement(db).IsEntitledAsync(Tenant, CancellationToken.None));
    }

    [Fact]
    public async Task An_older_revision_changes_nothing()
    {
        await using var db = ExternalDriveTestKit.NewDb();
        var connection = await ExternalDriveTestKit.ConnectAsync(db, Tenant);
        await Handle(db, new FakeMessageBus(), Event(5, featureValue: "True", grantsAccess: true));

        var bus = new FakeMessageBus();
        await Handle(db, bus, Event(4, featureValue: "False", grantsAccess: true));

        Assert.Equal(CloudConnectionState.Active, connection.State);
        Assert.Empty(bus.Published);
    }

    [Fact]
    public async Task A_repeated_loss_does_not_suspend_or_warn_twice()
    {
        await using var db = ExternalDriveTestKit.NewDb();
        await ExternalDriveTestKit.ConnectAsync(db, Tenant);
        await Handle(db, new FakeMessageBus(), Event(1, featureValue: "False", grantsAccess: true));

        var bus = new FakeMessageBus();
        await Handle(db, bus, Event(1, featureValue: "False", grantsAccess: true));

        Assert.Empty(bus.Published);
        Assert.Single(await db.CloudConnectionAuditEntries.IgnoreQueryFilters().ToListAsync());
    }

    // Guardado antes de publicar: al publicar no queda nada pendiente.
    private static bool HasPendingChanges(CloudStorageDbContext db)
    {
        db.ChangeTracker.DetectChanges();
        return db.ChangeTracker.HasChanges();
    }

    private static Task Handle(
        CloudStorageDbContext db,
        FakeMessageBus bus,
        TenantEntitlementsChangedIntegrationEvent message
    )
    {
        var repository = new TenantCloudConnectionRepository(db);
        return ExternalDriveEntitlementsChangedConsumer.Handle(
            message,
            repository,
            new CloudConnectionLifecycle(repository, new FakeTokenRevoker()),
            new FakeSystemClock(Now),
            bus,
            new DbUnitOfWork(db),
            new NoOpCorrelation(),
            CancellationToken.None
        );
    }

    private static TenantEntitlementsChangedIntegrationEvent Event(
        long revision,
        string featureValue,
        bool grantsAccess
    ) =>
        new()
        {
            TenantId = Tenant,
            RevisionNumber = revision,
            ChangedKeys = [ExternalDriveEntitlement.FeatureKey],
            PlanCode = "enterprise",
            SubscriptionStatus = grantsAccess ? "Active" : "Suspended",
            SeatCount = 1,
            AvailableSeatCount = 0,
            EntitlementValues = new Dictionary<string, string> { [ExternalDriveEntitlement.FeatureKey] = featureValue },
            GrantsAccess = grantsAccess,
        };
}
