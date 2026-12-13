using Microsoft.EntityFrameworkCore;
using TaxVision.Postmaster.Infrastructure.Persistence;

namespace TaxVision.Postmaster.Infrastructure.Retention;

/// <summary>
/// F2-03 (CA-10, CA-14, D-41): vacía el cuerpo crudo de los avisos del proveedor (puede traer códigos y
/// direcciones) pasado el corte. Quedan el tipo, la fecha y el motivo de cada evento.
/// </summary>
public sealed class SentMessageEventPayloadRetentionPurger(PostmasterDbContext db)
{
    public static readonly TimeSpan Retention = TimeSpan.FromDays(90);

    // Un UPDATE por lote, sin traer filas; limpieza de plataforma, cruza oficinas.
    public async Task<int> ClearAsync(DateTime cutoffUtc, int batchSize, CancellationToken ct)
    {
        var total = 0;
        while (!ct.IsCancellationRequested)
        {
            var cleared = await db
                .SentMessageEvents.IgnoreQueryFilters()
                .Where(e => e.EventAtUtc < cutoffUtc && e.RawPayload != null)
                .OrderBy(e => e.EventAtUtc)
                .Take(batchSize)
                .ExecuteUpdateAsync(s => s.SetProperty(e => e.RawPayload, (string?)null), ct);
            total += cleared;
            if (cleared < batchSize)
                break;
        }

        while (!ct.IsCancellationRequested)
        {
            var cleared = await db
                .UnmatchedDeliveryFeedback.IgnoreQueryFilters()
                .Where(f => f.ReceivedAtUtc < cutoffUtc && f.RawPayload != null)
                .OrderBy(f => f.ReceivedAtUtc)
                .Take(batchSize)
                .ExecuteUpdateAsync(s => s.SetProperty(f => f.RawPayload, (string?)null), ct);
            total += cleared;
            if (cleared < batchSize)
                break;
        }

        return total;
    }
}
