using Microsoft.EntityFrameworkCore;
using TaxVision.Notification.Domain.Emailing.Sending;
using TaxVision.Notification.Infrastructure.Persistence;

namespace TaxVision.Notification.Infrastructure.Retention;

/// <summary>
/// F2-03 (CA-14, D-41): vacía el HTML y el texto de los correos ya terminados antes del corte. La fila queda
/// (asunto, destinatarios, estado y fechas) para el historial de envíos.
/// </summary>
public sealed class OutboundEmailBodyRetentionPurger(NotificationDbContext db)
{
    // Un UPDATE por lote, sin traer filas.
    public async Task<int> ClearBodiesAsync(DateTime cutoffUtc, int batchSize, CancellationToken ct)
    {
        var total = 0;
        while (!ct.IsCancellationRequested)
        {
            var cleared = await db
                .OutboundEmailMessages.IgnoreQueryFilters()
                .Where(m =>
                    m.CreatedAtUtc < cutoffUtc
                    && OutboundEmailMessage.FinishedStatuses.Contains(m.Status)
                    && (m.HtmlBody != string.Empty || m.TextBody != string.Empty)
                )
                .OrderBy(m => m.CreatedAtUtc)
                .Take(batchSize)
                .ExecuteUpdateAsync(
                    s => s.SetProperty(m => m.HtmlBody, string.Empty).SetProperty(m => m.TextBody, string.Empty),
                    ct
                );
            total += cleared;

            if (cleared < batchSize)
                return total;
        }

        return total;
    }
}
