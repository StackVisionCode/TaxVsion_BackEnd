using Microsoft.EntityFrameworkCore;
using TaxVision.Connectors.Application.Messages;
using TaxVision.Connectors.Domain.Sending;

namespace TaxVision.Connectors.Infrastructure.Persistence.Repositories;

/// <summary>
/// Recibos del envío M2M: la oficina y el buzón ya los validó el handler, así que se filtra explícito por ellos sin
/// depender del tenant del contexto (mismo criterio que los lookups de cuentas del envío).
/// </summary>
public sealed class OutboundSendReceiptRepository(ConnectorsDbContext db) : IOutboundSendReceiptRepository
{
    public Task<OutboundSendReceipt?> FindAsync(Guid tenantId, Guid accountId, string key, CancellationToken ct) =>
        db
            .OutboundSendReceipts.IgnoreQueryFilters()
            .FirstOrDefaultAsync(
                r => r.TenantId == tenantId && r.AccountId == accountId && r.IdempotencyKey == key,
                ct
            );

    public Task<int> CountAutomatedSinceAsync(Guid accountId, DateTime sinceUtc, CancellationToken ct) =>
        db
            .OutboundSendReceipts.IgnoreQueryFilters()
            .CountAsync(
                r =>
                    r.AccountId == accountId
                    && r.Automated
                    && r.CreatedAtUtc >= sinceUtc
                    && r.Status != OutboundSendReceiptStatus.Failed,
                ct
            );

    public async Task AddAsync(OutboundSendReceipt receipt, CancellationToken ct) =>
        await db.OutboundSendReceipts.AddAsync(receipt, ct);

    public Task<int> PurgeOlderThanAsync(Guid accountId, DateTime cutoffUtc, CancellationToken ct) =>
        db
            .OutboundSendReceipts.IgnoreQueryFilters()
            .Where(r => r.AccountId == accountId && r.CreatedAtUtc < cutoffUtc)
            .ExecuteDeleteAsync(ct);
}
