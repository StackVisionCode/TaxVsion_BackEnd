using TaxVision.Connectors.Domain.Sending;

namespace TaxVision.Connectors.Application.Messages;

/// <summary>Recibos de idempotencia de los envíos por el buzón (SCR-PC).</summary>
public interface IOutboundSendReceiptRepository
{
    Task<OutboundSendReceipt?> FindAsync(Guid tenantId, Guid accountId, string key, CancellationToken ct);

    /// <summary>Envíos automáticos del buzón desde <paramref name="sinceUtc"/> que no fallaron (tope diario).</summary>
    Task<int> CountAutomatedSinceAsync(Guid accountId, DateTime sinceUtc, CancellationToken ct);

    Task AddAsync(OutboundSendReceipt receipt, CancellationToken ct);

    /// <summary>Limpieza al insertar: borra los recibos del buzón más viejos que el corte.</summary>
    Task<int> PurgeOlderThanAsync(Guid accountId, DateTime cutoffUtc, CancellationToken ct);
}
