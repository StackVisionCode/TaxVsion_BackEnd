using BuildingBlocks.Messaging.TenantIntegrationEvents;
using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Reminder.Application.Purge;
using TaxVision.Reminder.Domain.Permissions;
using TaxVision.Reminder.Domain.RateLimiting;
using TaxVision.Reminder.Domain.ValueObjects;
using TaxVision.Reminder.Infrastructure.Persistence;
using TaxVision.Reminder.Infrastructure.Purge;
using TaxVision.Reminder.Tests.Reminders;
using Wolverine;

namespace TaxVision.Reminder.Tests.Integration;

/// <summary>V2-F5-L11: la purga borra solo la oficina pedida, desagenda lo pendiente y acusa en cada pasada.</summary>
public sealed class ReminderTenantPurgeConsumerTests : IAsyncLifetime
{
    private readonly Guid _target = Guid.NewGuid();
    private readonly Guid _other = Guid.NewGuid();

    public async Task InitializeAsync()
    {
        await SeedAsync(_target);
        await SeedAsync(_other);
    }

    public async Task DisposeAsync()
    {
        await using var db = NewContext();
        foreach (var tenantId in new[] { _target, _other })
            await new ReminderTenantPurgeParticipant(db, new RecordingScheduler()).PurgeAsync(tenantId, default);
    }

    [Fact]
    public async Task Deletes_only_the_target_tenant()
    {
        var scheduler = new RecordingScheduler();
        var bus = new TestMessageContext();

        await RunAsync(_target, scheduler, bus);

        Assert.Equal(0, await CountAsync(_target));
        Assert.Equal(4, await CountAsync(_other));
        Assert.Single(scheduler.Unscheduled);

        var ack = Assert.Single(Acks(bus));
        Assert.Equal("Reminder", ack.Service);
        Assert.Equal(_target, ack.PurgedTenantId);
        Assert.Equal(4, ack.DeletedRecords);
        Assert.Equal(0, ack.DeletedFiles);
        Assert.Empty(ack.RetainedLegalExceptions);
    }

    [Fact]
    public async Task Second_request_is_harmless()
    {
        await RunAsync(_target, new RecordingScheduler(), new TestMessageContext());
        var bus = new TestMessageContext();

        await RunAsync(_target, new RecordingScheduler(), bus, attempt: 2);

        var ack = Assert.Single(Acks(bus));
        Assert.Equal(0, ack.DeletedRecords);
        Assert.Equal(0, await CountAsync(_target));
        Assert.Equal(4, await CountAsync(_other));
    }

    [Fact]
    public async Task Platform_tenant_is_never_purged()
    {
        var bus = new TestMessageContext();

        await RunAsync(PlatformTenant.Id, new RecordingScheduler(), bus);

        Assert.Empty(Acks(bus));
        Assert.Equal(4, await CountAsync(_target));
    }

    private static async Task RunAsync(
        Guid tenantId,
        RecordingScheduler scheduler,
        TestMessageContext bus,
        int attempt = 1
    )
    {
        await using var db = NewContext();
        await ReminderTenantPurgeConsumer.Handle(
            new TenantPurgeRequestedIntegrationEvent
            {
                TenantId = tenantId,
                PurgedTenantId = tenantId,
                PurgeRunId = Guid.NewGuid(),
                Attempt = attempt,
                ClosedAtUtc = DateTime.UtcNow.AddDays(-120),
                RequestedAtUtc = DateTime.UtcNow,
            },
            new ReminderTenantPurgeParticipant(db, scheduler),
            db,
            bus,
            NullLogger<ITenantPurgeParticipant>.Instance,
            CancellationToken.None
        );
    }

    private static IEnumerable<TenantPurgeStepCompletedIntegrationEvent> Acks(TestMessageContext bus) =>
        bus.Published.Select(m => m is Envelope e ? e.Message : m).OfType<TenantPurgeStepCompletedIntegrationEvent>();

    private static async Task SeedAsync(Guid tenantId)
    {
        var nowUtc = DateTime.UtcNow;
        await using var db = NewContext();
        db.Reminders.Add(
            ReminderAggregate
                .Create(
                    tenantId,
                    Guid.NewGuid(),
                    ReminderSubject.Create("Purge probe", null).Value,
                    ReminderTarget.Create(ReminderCategory.General, null).Value,
                    ReminderSchedule.Absolute(nowUtc.AddDays(1), nowUtc).Value,
                    ReminderTimeZone.Create("UTC").Value,
                    RequestKey.Create($"purge-probe-{Guid.NewGuid():N}").Value,
                    nowUtc
                )
                .Value
        );
        db.UserPermissionsProjections.Add(
            UserPermissionsProjection.Create(tenantId, Guid.NewGuid(), 1, ["reminders.read"], [])
        );
        db.RolePermissionsProjections.Add(
            RolePermissionsProjection.Create(tenantId, Guid.NewGuid(), "Staff", 1, ["reminders.read"])
        );
        db.TenantPlanCodeProjections.Add(TenantPlanCodeProjection.Create(tenantId, "enterprise", 1));
        await db.SaveChangesAsync();
    }

    private static async Task<int> CountAsync(Guid tenantId)
    {
        await using var db = NewContext();
        return await db.Reminders.IgnoreQueryFilters().CountAsync(r => r.TenantId == tenantId)
            + await db.UserPermissionsProjections.IgnoreQueryFilters().CountAsync(r => r.TenantId == tenantId)
            + await db.RolePermissionsProjections.IgnoreQueryFilters().CountAsync(r => r.TenantId == tenantId)
            + await db.TenantPlanCodeProjections.IgnoreQueryFilters().CountAsync(r => r.TenantId == tenantId);
    }

    private static ReminderDbContext NewContext() =>
        new(
            new DbContextOptionsBuilder<ReminderDbContext>()
                .UseSqlServer(ReminderTestDatabase.ConnectionString)
                .Options,
            new NoTenant()
        );

    private sealed class NoTenant : ITenantContext
    {
        public Guid TenantId => Guid.Empty;
        public bool HasTenant => false;

        public void SetTenant(Guid id) { }
    }
}
