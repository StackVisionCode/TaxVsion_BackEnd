using BuildingBlocks.Common;
using Microsoft.EntityFrameworkCore;
using TaxVision.Customer.Application.Platform;
using TaxVision.Customer.Domain.Audit;
using TaxVision.Customer.Domain.Customers;

namespace TaxVision.Customer.Infrastructure.Persistence;

/// <summary>
/// V2-F5-L06: lecturas de la consola sobre una oficina. El token es del operador (tenant Platform), así que se salta el
/// filtro ambiental y se filtra por la oficina de la ruta de forma explícita. Solo conteos y metadatos.
/// </summary>
public sealed class CustomerPlatformReadService(CustomerDbContext db) : ICustomerPlatformReadService
{
    private const int MaxPageSize = 100;

    private static readonly string[] RevealActions =
    [
        CustomerAuditAction.FiscalProfileTaxIdentifierRevealed,
        CustomerAuditAction.DirectoryExported,
        CustomerAuditAction.FullTaxIdsExported,
        CustomerAuditAction.FullTaxIdsExportDownloaded,
    ];

    public async Task<CustomerTenantSummaryResponse> GetTenantSummaryAsync(Guid tenantId, CancellationToken ct)
    {
        var groups = await db
            .Customers.AsNoTracking()
            .IgnoreQueryFilters()
            .Where(c => c.TenantId == tenantId)
            .GroupBy(c => new { c.Status, c.Kind })
            .Select(g => new
            {
                g.Key.Status,
                g.Key.Kind,
                Count = g.Count(),
            })
            .ToListAsync(ct);

        int Count(Func<CustomerStatus, CustomerKind, bool> match) =>
            groups.Where(g => match(g.Status, g.Kind)).Sum(g => g.Count);

        return new CustomerTenantSummaryResponse(
            Count((_, _) => true),
            Count((status, _) => status == CustomerStatus.Active),
            Count((status, _) => status == CustomerStatus.Inactive),
            Count((status, _) => status == CustomerStatus.Archived),
            Count((_, kind) => kind == CustomerKind.Individual),
            Count((_, kind) => kind == CustomerKind.Business)
        );
    }

    public async Task<PagedResult<CustomerRevealAuditEntryResponse>> ListRevealAuditAsync(
        Guid tenantId,
        int page,
        int size,
        CancellationToken ct
    )
    {
        page = Math.Max(page, 1);
        size = Math.Clamp(size, 1, MaxPageSize);
        var query = db
            .CustomerAuditLogs.AsNoTracking()
            .IgnoreQueryFilters()
            .Where(l => l.TenantId == tenantId && RevealActions.Contains(l.Action));

        var total = await query.CountAsync(ct);
        // Proyección cerrada: IP, navegador y Details nunca salen de la base.
        var rows = await query
            .OrderByDescending(l => l.OccurredAtUtc)
            .ThenByDescending(l => l.Id)
            .Skip((page - 1) * size)
            .Take(size)
            .Select(l => new
            {
                l.CustomerId,
                l.ActorUserId,
                l.Action,
                l.Outcome,
                l.OccurredAtUtc,
            })
            .ToListAsync(ct);

        var items = rows.Select(r => new CustomerRevealAuditEntryResponse(
                r.CustomerId == Guid.Empty ? null : r.CustomerId,
                r.ActorUserId,
                r.Action,
                r.Outcome,
                r.OccurredAtUtc
            ))
            .ToList();
        return new PagedResult<CustomerRevealAuditEntryResponse>(items, page, size, total);
    }
}
