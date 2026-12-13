using Microsoft.EntityFrameworkCore;
using TaxVision.FinancialInsights.Application.Imports.Exports;
using TaxVision.FinancialInsights.Domain.Imports;

namespace TaxVision.FinancialInsights.Infrastructure.Persistence.Repositories;

/// <summary>
/// CP-08: movimientos de toda la oficina para su exportación, con el nombre del cliente y el banco del estado de
/// cuenta. IgnoreQueryFilters + tenant explícito (scope de Wolverine sin tenant ambiental). Solo lectura.
/// </summary>
public sealed class OfficeMovementsExportReader(FinancialInsightsDbContext db) : IOfficeMovementsExportReader
{
    public Task<int> CountAsync(Guid tenantId, CancellationToken ct = default) => Movements(tenantId).CountAsync(ct);

    public async Task<IReadOnlyList<OfficeMovementExportRow>> ReadPageAsync(
        Guid tenantId,
        int pageIndex,
        int pageSize,
        CancellationToken ct = default
    ) =>
        await (
            from m in Movements(tenantId)
            join d in db.ImportDocuments.IgnoreQueryFilters().Where(d => d.TenantId == tenantId)
                on m.ImportDocumentId equals d.Id
                into documents
            from d in documents.DefaultIfEmpty()
            orderby m.CreatedAtUtc, m.Id
            select new OfficeMovementExportRow(
                m.Id,
                m.CustomerId,
                db.CustomerDirectoryProjections.IgnoreQueryFilters()
                    .Where(c => c.TenantId == tenantId && c.CustomerId == m.CustomerId)
                    .Select(c => c.DisplayName)
                    .FirstOrDefault(),
                m.TransactionDate,
                m.Description,
                m.Direction,
                m.Amount,
                m.Currency,
                m.SuggestedCategory,
                m.ReviewStatus,
                m.SourcePage,
                d == null ? null : d.InstitutionName,
                d == null ? null : d.AccountLast4,
                m.CreatedAtUtc,
                m.LastEditedAtUtc
            )
        )
            .Skip(pageIndex * pageSize)
            .Take(pageSize)
            .AsNoTracking()
            .ToListAsync(ct);

    private IQueryable<FinancialMovement> Movements(Guid tenantId) =>
        db.FinancialMovements.IgnoreQueryFilters().Where(m => m.TenantId == tenantId);
}
