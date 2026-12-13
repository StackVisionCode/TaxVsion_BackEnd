using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Domain.Platform;

namespace TaxVision.Auth.Infrastructure.Persistence.Repositories;

/// <summary>Escritura de la auditoría de operadores. Sin métodos de cambio ni borrado (DV2-08).</summary>
public sealed class PlatformAuditStore(AuthDbContext db) : IPlatformAuditStore
{
    public Task<bool> ExistsAsync(Guid eventId, CancellationToken ct) =>
        db
            .PlatformAuditEntries.IgnoreQueryFilters()
            .AnyAsync(entry => entry.TenantId == PlatformTenant.Id && entry.EventId == eventId, ct);

    public Task<bool> HasSimilarSinceAsync(
        Guid targetTenantId,
        Guid operatorUserId,
        string action,
        DateTime sinceUtc,
        CancellationToken ct
    ) =>
        db
            .PlatformAuditEntries.IgnoreQueryFilters()
            .AnyAsync(
                entry =>
                    entry.TenantId == PlatformTenant.Id
                    && entry.TargetTenantId == targetTenantId
                    && entry.OperatorUserId == operatorUserId
                    && entry.Action == action
                    && entry.OccurredAtUtc >= sinceUtc,
                ct
            );

    public void Add(PlatformAuditEntry entry) => db.PlatformAuditEntries.Add(entry);

    public void Discard(PlatformAuditEntry entry) => db.Entry(entry).State = EntityState.Detached;
}
