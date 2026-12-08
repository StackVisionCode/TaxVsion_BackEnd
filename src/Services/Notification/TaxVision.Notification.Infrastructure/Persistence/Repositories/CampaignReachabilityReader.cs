using Microsoft.EntityFrameworkCore;
using TaxVision.Notification.Application.Abstractions;
using TaxVision.Notification.Domain.Notifications;
using TaxVision.Notification.Domain.Preferences;

namespace TaxVision.Notification.Infrastructure.Persistence.Repositories;

/// <summary>
/// Una consulta por lote: la cuenta de portal activa de cada cliente con subconsultas por usuario (directorio,
/// preferencias y dispositivos frescos). Siempre filtrada por la oficina pedida.
/// </summary>
public sealed class CampaignReachabilityReader(NotificationDbContext db) : ICampaignReachabilityReader
{
    public async Task<IReadOnlyList<PortalReachabilityFacts>> ReadAsync(
        Guid tenantId,
        IReadOnlyCollection<Guid> customerIds,
        NotificationCategory category,
        DateTime devicesSeenSinceUtc,
        CancellationToken ct
    )
    {
        var ids = customerIds.ToList();
        return await db
            .CustomerPortalAccountProjections.AsNoTracking()
            .IgnoreQueryFilters()
            .Where(p => p.TenantId == tenantId && p.IsActive && ids.Contains(p.CustomerId))
            .Select(p => new PortalReachabilityFacts(
                p.CustomerId,
                db.UserEmailDirectoryEntries.IgnoreQueryFilters()
                    .Any(d => d.TenantId == tenantId && d.UserId == p.UserId && !d.IsActive),
                db.UserNotificationPreferences.IgnoreQueryFilters()
                    .Where(x =>
                        x.TenantId == tenantId
                        && x.UserId == p.UserId
                        && x.Category == category
                        && x.Channel == NotificationChannel.Push
                    )
                    .Select(x => (bool?)x.Enabled)
                    .FirstOrDefault(),
                db.UserNotificationPreferences.IgnoreQueryFilters()
                    .Where(x =>
                        x.TenantId == tenantId
                        && x.UserId == p.UserId
                        && x.Category == category
                        && x.Channel == NotificationChannel.InApp
                    )
                    .Select(x => (bool?)x.Enabled)
                    .FirstOrDefault(),
                db.PushDeviceTokens.IgnoreQueryFilters()
                    .Count(t =>
                        t.TenantId == tenantId
                        && t.UserId == p.UserId
                        && t.IsActive
                        && t.Platform == PushPlatform.Web
                        && (t.LastSeenAtUtc ?? t.RegisteredAtUtc) >= devicesSeenSinceUtc
                    ),
                db.PushDeviceTokens.IgnoreQueryFilters()
                    .Count(t =>
                        t.TenantId == tenantId
                        && t.UserId == p.UserId
                        && t.IsActive
                        && t.Platform != PushPlatform.Web
                        && t.Platform != PushPlatform.ApnsVoip
                        && (t.LastSeenAtUtc ?? t.RegisteredAtUtc) >= devicesSeenSinceUtc
                    )
            ))
            .ToListAsync(ct);
    }
}
