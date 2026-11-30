using BuildingBlocks.Quotas;
using Microsoft.EntityFrameworkCore;
using TaxVision.Signature.Application.Quota;
using TaxVision.Signature.Infrastructure.Persistence;

namespace TaxVision.Signature.Infrastructure.Quota;

/// <summary>Consultas agregadas sobre <c>QuotaReservations</c> y <c>QuotaCounters</c> de la base de Signature.</summary>
public sealed class EfSignatureQuotaUsageReader(SignatureDbContext db) : ISignatureQuotaUsageReader
{
    public async Task<IReadOnlyList<Guid>> ListTenantsWithExpiredReservationsAsync(
        DateTime nowUtc,
        CancellationToken ct
    ) =>
        await db.Set<QuotaReservation>()
            .AsNoTracking()
            .Where(r =>
                r.Key == SignatureRequestQuota.Key
                && r.Status == QuotaReservationStatus.Reserved
                && r.ExpiresAtUtc != null
                && r.ExpiresAtUtc <= nowUtc
            )
            .Select(r => r.TenantId)
            .Distinct()
            .ToListAsync(ct);

    public async Task<IReadOnlyList<Guid>> ListTenantsWithUsageSinceAsync(DateTime sinceUtc, CancellationToken ct) =>
        await db.Set<QuotaCounter>()
            .AsNoTracking()
            .Where(c => c.Key == SignatureRequestQuota.Key && c.UpdatedAtUtc >= sinceUtc)
            .Select(c => c.TenantId)
            .Distinct()
            .ToListAsync(ct);
}
