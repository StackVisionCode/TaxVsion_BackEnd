using BuildingBlocks.Messaging.CustomerIntegrationEvents;
using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Reminder.Application.Purge;
using TaxVision.Reminder.Domain.ValueObjects;
using TaxVision.Reminder.Infrastructure.Persistence;
using TaxVision.Reminder.Infrastructure.Purge;
using TaxVision.Reminder.Tests.Reminders;

namespace TaxVision.Reminder.Tests.Integration;

/// <summary>PB-07: "Delete client" borra los recordatorios del cliente y desagenda los pendientes. Oficina propia.</summary>
public sealed class ReminderCustomerErasureConsumerTests : IAsyncLifetime
{
    private readonly Guid _tenantId = Guid.NewGuid();
    private readonly Guid _customerId = Guid.NewGuid();
    private readonly Guid _otherCustomerId = Guid.NewGuid();
    private readonly Guid _erasureId = Guid.NewGuid();
    private Guid _pendingId;

    public async Task InitializeAsync()
    {
        await using var db = NewContext();
        var pending = NewReminder(_customerId);
        var fired = NewReminder(_customerId);
        Assert.True(fired.MarkFired(DateTime.UtcNow).IsSuccess);
        _pendingId = pending.Id;
        db.Reminders.AddRange(pending, fired, NewReminder(_otherCustomerId), NewReminder(null));
        await db.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        await using var db = NewContext();
        await new ReminderTenantPurgeParticipant(db, new RecordingScheduler()).PurgeAsync(_tenantId, default);
    }

    [Fact]
    public async Task Deletes_the_customer_reminders_and_keeps_the_others()
    {
        var scheduler = new RecordingScheduler();

        var ack = await RunAsync(_tenantId, scheduler, attempt: 1);

        Assert.NotNull(ack);
        Assert.Equal("Reminder", ack.Service);
        Assert.Equal(_erasureId, ack.ErasureId);
        Assert.Equal(2, ack.DeletedRecords);
        Assert.Equal(_pendingId, Assert.Single(scheduler.Unscheduled));

        await using var db = NewContext();
        var left = await db
            .Reminders.IgnoreQueryFilters()
            .Where(r => r.TenantId == _tenantId)
            .Select(r => r.CustomerId)
            .ToListAsync();
        Assert.Equal(2, left.Count);
        Assert.DoesNotContain(_customerId, left.Cast<Guid?>());
    }

    [Fact]
    public async Task Second_request_is_harmless()
    {
        await RunAsync(_tenantId, new RecordingScheduler(), attempt: 1);

        var retry = await RunAsync(_tenantId, new RecordingScheduler(), attempt: 2);

        Assert.NotNull(retry);
        Assert.Equal(0, retry.DeletedRecords);
    }

    [Fact]
    public async Task Platform_tenant_is_ignored()
    {
        var ack = await RunAsync(PlatformTenant.Id, new RecordingScheduler(), attempt: 1);

        Assert.Null(ack);
    }

    private async Task<CustomerErasureStepCompletedIntegrationEvent?> RunAsync(
        Guid tenantId,
        RecordingScheduler scheduler,
        int attempt
    )
    {
        await using var db = NewContext();
        return await ReminderCustomerErasureConsumer.Handle(
            new CustomerErasureRequestedIntegrationEvent
            {
                TenantId = tenantId,
                CustomerId = _customerId,
                ErasureId = _erasureId,
                RequestedByUserId = Guid.NewGuid(),
                RequestedAtUtc = DateTime.UtcNow,
                Attempt = attempt,
            },
            new ReminderCustomerErasureParticipant(db, scheduler),
            db,
            NullLogger<ICustomerErasureParticipant>.Instance,
            CancellationToken.None
        );
    }

    private ReminderAggregate NewReminder(Guid? customerId)
    {
        var nowUtc = DateTime.UtcNow;
        return ReminderAggregate
            .Create(
                _tenantId,
                Guid.NewGuid(),
                ReminderSubject.Create("Call with Jane Doe", null).Value,
                ReminderTarget.Create(ReminderCategory.Calendar, Guid.NewGuid()).Value,
                ReminderSchedule.Absolute(nowUtc.AddDays(1), nowUtc).Value,
                ReminderTimeZone.Create("UTC").Value,
                RequestKey.Create($"erasure-probe-{Guid.NewGuid():N}").Value,
                nowUtc,
                customerId
            )
            .Value;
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
