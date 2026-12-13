using BuildingBlocks.Messaging.CustomerIntegrationEvents;
using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using TaxVision.Reminder.Application.Reminders.Abstractions;
using TaxVision.Reminder.Domain.Reminders;
using TaxVision.Reminder.Infrastructure.Persistence;

namespace TaxVision.Reminder.Infrastructure.Purge;

/// <summary>
/// PB-07: borra los recordatorios del cliente (los que llegaron con su <c>CustomerId</c>) y desagenda los pendientes.
/// </summary>
public sealed class ReminderCustomerErasureParticipant(ReminderDbContext db, IReminderScheduler scheduler)
    : ICustomerErasureParticipant
{
    public string Service => "Reminder";

    public async Task<CustomerErasureOutcome> EraseAsync(Guid tenantId, Guid customerId, CancellationToken ct)
    {
        if (tenantId == PlatformTenant.Id || tenantId == Guid.Empty || customerId == Guid.Empty)
            return new CustomerErasureOutcome(0, 0);

        var reminders = db
            .Reminders.IgnoreQueryFilters()
            .Where(r => r.TenantId == tenantId && r.CustomerId == customerId);

        // Los pendientes tienen trigger en Quartz: se desagendan después de borrar (igual que la purga).
        var pendingIds = await reminders
            .Where(r => r.Status == ReminderStatus.Scheduled || r.Status == ReminderStatus.Snoozed)
            .Select(r => r.Id)
            .ToListAsync(ct);

        long deleted = await reminders.ExecuteDeleteAsync(ct);

        foreach (var reminderId in pendingIds)
            await scheduler.UnscheduleAsync(tenantId, reminderId, ct);

        return new CustomerErasureOutcome(0, deleted);
    }
}
