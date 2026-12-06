using Microsoft.EntityFrameworkCore;
using TaxVision.PaymentClient.Application.Abstractions;
using TaxVision.PaymentClient.Domain.Audit;

namespace TaxVision.PaymentClient.Infrastructure.Persistence.Repositories;

/// <summary>Lee la auditoría propia: la reposición es cross-tenant, por eso sin filtro de oficina.</summary>
public sealed class RepublishLedger(PaymentClientDbContext db) : IRepublishLedger
{
    public async Task<IReadOnlyList<Guid>> FindRepublishedAsync(Guid causationId, CancellationToken ct = default) =>
        await db
            .AuditEntries.AsNoTracking()
            .IgnoreQueryFilters()
            .Where(entry =>
                entry.Action == PaymentAuditAction.TenantPaymentSignalRepublished && entry.CausationId == causationId
            )
            .Select(entry => entry.AggregateId)
            .ToListAsync(ct);
}
