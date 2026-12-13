using BuildingBlocks.Common;
using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Domain.Platform;

namespace TaxVision.Auth.Infrastructure.Persistence.Repositories;

/// <summary>Lectura de la auditoría de operadores (V2-F2-L03): solo filas de la oficina de plataforma, sin rastreo.</summary>
public sealed class PlatformAuditReader(AuthDbContext db) : IPlatformAuditReader
{
    public async Task<PagedResult<PlatformAuditEntry>> ListAsync(
        PlatformAuditFilter filter,
        int page,
        int size,
        CancellationToken ct
    )
    {
        var query = Filtered(filter);
        var total = await query.CountAsync(ct);
        var items = await Ordered(query).Skip((page - 1) * size).Take(size).ToListAsync(ct);
        return new PagedResult<PlatformAuditEntry>(items, page, size, total);
    }

    public async Task<IReadOnlyList<PlatformAuditEntry>> ExportAsync(
        PlatformAuditFilter filter,
        int take,
        CancellationToken ct
    ) => await Ordered(Filtered(filter)).Take(take).ToListAsync(ct);

    private IQueryable<PlatformAuditEntry> Filtered(PlatformAuditFilter filter)
    {
        var query = db
            .PlatformAuditEntries.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(entry => entry.TenantId == PlatformTenant.Id);
        if (filter.OperatorUserId is { } operatorUserId)
            query = query.Where(entry => entry.OperatorUserId == operatorUserId);
        if (filter.TargetTenantId is { } targetTenantId)
            query = query.Where(entry => entry.TargetTenantId == targetTenantId);
        if (filter.Action is { } action)
            query = query.Where(entry => entry.Action == action);
        if (filter.Outcome is { } outcome)
            query = query.Where(entry => entry.Outcome == outcome);
        if (filter.ExcludedActions is { Count: > 0 } excluded)
            // Tampoco sale lo demás que se hizo sobre ese mismo recurso: delataría la acción excluida.
            query = query.Where(entry =>
                !db.PlatformAuditEntries.Any(hidden =>
                    hidden.TenantId == PlatformTenant.Id
                    && hidden.TargetTenantId == entry.TargetTenantId
                    && hidden.ResourceType == entry.ResourceType
                    && hidden.ResourceId == entry.ResourceId
                    && excluded.Contains(hidden.Action)
                )
            );
        if (filter.FromUtc is { } from)
            query = query.Where(entry => entry.OccurredAtUtc >= from);
        if (filter.ToUtc is { } to)
            query = query.Where(entry => entry.OccurredAtUtc < to);
        return query;
    }

    private static IQueryable<PlatformAuditEntry> Ordered(IQueryable<PlatformAuditEntry> query) =>
        query.OrderByDescending(entry => entry.OccurredAtUtc).ThenByDescending(entry => entry.Id);
}
