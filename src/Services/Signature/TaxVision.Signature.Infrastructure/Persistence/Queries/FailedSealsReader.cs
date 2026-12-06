using Microsoft.EntityFrameworkCore;
using TaxVision.Signature.Application.Platform;

namespace TaxVision.Signature.Infrastructure.Persistence.Queries;

public sealed class FailedSealsReader(SignatureDbContext db) : IFailedSealsReader
{
    public async Task<FailedSealsResponse> ListAsync(Guid? tenantId, int take, CancellationToken ct)
    {
        // Cross-tenant a propósito (consulta de plataforma): el filtro va explícito.
        var failed = db
            .SignatureRequests.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(request => request.SealingFailedAtUtc != null && (tenantId == null || request.TenantId == tenantId));

        var byTenant = await failed
            .GroupBy(request => request.TenantId)
            .Select(group => new FailedSealTenantCount(group.Key, group.Count()))
            .ToListAsync(ct);

        var items = await failed
            .OrderByDescending(request => request.SealingFailedAtUtc)
            .Take(take)
            .Select(request => new FailedSealItem(
                request.Id,
                request.TenantId,
                request.SealingFailedAtUtc!.Value,
                request.CompletedAtUtc,
                db.RequestDocuments.IgnoreQueryFilters().Count(d => d.SignatureRequestId == request.Id),
                db.RequestDocuments.IgnoreQueryFilters()
                    .Count(d => d.SignatureRequestId == request.Id && d.SealedFileId == null)
            ))
            .ToListAsync(ct);

        return new FailedSealsResponse(
            byTenant.Sum(row => row.Count),
            byTenant.OrderByDescending(row => row.Count).ToList(),
            items
        );
    }
}
