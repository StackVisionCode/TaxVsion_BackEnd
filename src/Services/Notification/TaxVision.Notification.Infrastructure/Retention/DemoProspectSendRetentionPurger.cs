using System.Linq.Expressions;
using BuildingBlocks.Platform;
using Microsoft.EntityFrameworkCore;
using TaxVision.Notification.Domain.Notifications;
using TaxVision.Notification.Infrastructure.Persistence;

namespace TaxVision.Notification.Infrastructure.Retention;

/// <summary>NR-17: borra los registros de los correos de la demo pública al vencer su plazo (D §1.4).</summary>
public sealed class DemoProspectSendRetentionPurger(NotificationDbContext db)
{
    public async Task<int> PurgeAsync(DateTime nowUtc, int batchSize, CancellationToken ct)
    {
        var codeCutoff = nowUtc - DemoProspectRetention.VerificationCodeRetention;
        var demoCutoff = nowUtc.AddMonths(-DemoProspectRetention.RetentionMonths);

        var codes = await DeleteAsync(
            log => log.TemplateKey == DemoProspectRetention.VerificationCodeTemplate && log.CreatedAtUtc < codeCutoff,
            batchSize,
            ct
        );
        var rest = await DeleteAsync(
            log => log.TemplateKey.StartsWith(DemoProspectRetention.TemplatePrefix) && log.CreatedAtUtc < demoCutoff,
            batchSize,
            ct
        );
        return codes + rest;
    }

    // Un DELETE por lote, cada uno su propia transacción; los intentos caen por la cascada de la FK.
    private async Task<int> DeleteAsync(
        Expression<Func<NotificationLog, bool>> expired,
        int batchSize,
        CancellationToken ct
    )
    {
        var total = 0;
        while (!ct.IsCancellationRequested)
        {
            var deleted = await db
                .NotificationLogs.IgnoreQueryFilters()
                .Where(expired)
                .OrderBy(log => log.CreatedAtUtc)
                .Take(batchSize)
                .ExecuteDeleteAsync(ct);
            total += deleted;

            if (deleted < batchSize)
                return total;
        }

        return total;
    }
}
