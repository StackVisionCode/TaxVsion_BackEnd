using BuildingBlocks.Messaging.TenantIntegrationEvents;
using Microsoft.EntityFrameworkCore;
using TaxVision.Reminder.Application.Reminders.Abstractions;
using TaxVision.Reminder.Domain.Permissions;
using TaxVision.Reminder.Domain.RateLimiting;
using TaxVision.Reminder.Domain.Reminders;
using TaxVision.Reminder.Infrastructure.Persistence;

namespace TaxVision.Reminder.Infrastructure.Purge;

/// <summary>V2-F5-L11: borra todo lo de la oficina en la base de Reminder (sin excepciones legales).</summary>
public sealed class ReminderTenantPurgeParticipant(ReminderDbContext db, IReminderScheduler scheduler)
    : ITenantPurgeParticipant
{
    /// <summary>Entidades con TenantId que se borran.</summary>
    public static IReadOnlyList<Type> PurgedEntities { get; } =
    [
        typeof(ReminderAggregate),
        typeof(UserPermissionsProjection),
        typeof(RolePermissionsProjection),
        typeof(TenantPlanCodeProjection),
    ];

    /// <summary>Entidades con TenantId que se conservan.</summary>
    public static IReadOnlyList<Type> RetainedEntities { get; } = [];

    public string Service => "Reminder";

    public async Task<TenantPurgeOutcome> PurgeAsync(Guid tenantId, CancellationToken ct)
    {
        // Los pendientes tienen trigger en Quartz: se desagendan después de borrar.
        var pendingIds = await db
            .Reminders.IgnoreQueryFilters()
            .Where(r =>
                r.TenantId == tenantId && (r.Status == ReminderStatus.Scheduled || r.Status == ReminderStatus.Snoozed)
            )
            .Select(r => r.Id)
            .ToListAsync(ct);

        long deleted = 0;
        deleted += await db.Reminders.IgnoreQueryFilters().Where(r => r.TenantId == tenantId).ExecuteDeleteAsync(ct);
        deleted += await db
            .UserPermissionsProjections.IgnoreQueryFilters()
            .Where(p => p.TenantId == tenantId)
            .ExecuteDeleteAsync(ct);
        deleted += await db
            .RolePermissionsProjections.IgnoreQueryFilters()
            .Where(p => p.TenantId == tenantId)
            .ExecuteDeleteAsync(ct);
        deleted += await db
            .TenantPlanCodeProjections.IgnoreQueryFilters()
            .Where(p => p.TenantId == tenantId)
            .ExecuteDeleteAsync(ct);

        foreach (var reminderId in pendingIds)
            await scheduler.UnscheduleAsync(tenantId, reminderId, ct);

        return new TenantPurgeOutcome(deleted);
    }
}
