using System.Linq.Expressions;
using BuildingBlocks.Common;
using Microsoft.EntityFrameworkCore;
using TaxVision.FinancialInsights.Application.Imports;
using TaxVision.FinancialInsights.Application.Imports.Abstractions;
using TaxVision.FinancialInsights.Application.Imports.Queries;
using TaxVision.FinancialInsights.Domain.Imports;

namespace TaxVision.FinancialInsights.Infrastructure.Persistence.Repositories;

internal static class FinancialMovementProjections
{
    public static readonly Expression<Func<FinancialMovement, FinancialMovementView>> ToView =
        m => new FinancialMovementView(
            m.Id,
            m.ImportDocumentId,
            m.TransactionDate,
            m.Description,
            m.Amount,
            m.Currency,
            m.Direction,
            m.SuggestedCategory,
            m.SourcePage,
            m.ReviewStatus == MovementReviewStatus.NeedsReview,
            m.ReviewStatus,
            m.Version,
            m.LastEditedAtUtc,
            m.LastEditedBy
        );
}

/// <summary>Análisis por cliente sobre el índice (TenantId, CustomerId, TransactionDate). Solo lectura.</summary>
public sealed class CustomerInsightsReader(FinancialInsightsDbContext db) : ICustomerInsightsReader
{
    public async Task<IReadOnlyList<MovementDayTotal>> TotalsByDayAsync(
        Guid tenantId,
        Guid customerId,
        CustomerMovementFilter filter,
        CancellationToken ct = default
    ) =>
        await Counted(tenantId, customerId, filter)
            .GroupBy(m => new
            {
                m.Currency,
                m.TransactionDate,
                m.Direction,
            })
            .Select(g => new MovementDayTotal(
                g.Key.Currency,
                g.Key.TransactionDate,
                g.Key.Direction,
                g.Sum(m => m.Amount),
                g.Count()
            ))
            .ToListAsync(ct);

    public async Task<IReadOnlyList<MovementCategoryTotal>> TotalsByCategoryAsync(
        Guid tenantId,
        Guid customerId,
        CustomerMovementFilter filter,
        CancellationToken ct = default
    )
    {
        var stored = await Counted(tenantId, customerId, filter)
            .GroupBy(m => new
            {
                m.Currency,
                m.SuggestedCategory,
                m.Direction,
            })
            .Select(g => new MovementCategoryTotal(
                g.Key.Currency,
                g.Key.SuggestedCategory,
                g.Key.Direction,
                g.Sum(m => m.Amount),
                g.Count()
            ))
            .ToListAsync(ct);
        // Varios textos guardados pueden leerse como la misma categoría: se juntan aquí.
        return stored
            .GroupBy(t => (t.Currency, Category: MovementCategories.Normalize(t.Category), t.Direction))
            .Select(g => new MovementCategoryTotal(
                g.Key.Currency,
                g.Key.Category,
                g.Key.Direction,
                g.Sum(t => t.Total),
                g.Sum(t => t.Count)
            ))
            .ToArray();
    }

    public async Task<IReadOnlyList<MovementStatusCount>> CountByStatusAsync(
        Guid tenantId,
        Guid customerId,
        CustomerMovementFilter filter,
        CancellationToken ct = default
    ) =>
        await Scope(tenantId, customerId, filter)
            .GroupBy(m => m.ReviewStatus)
            .Select(g => new MovementStatusCount(g.Key, g.Count()))
            .ToListAsync(ct);

    public Task<int> CountPossibleDuplicatesAsync(
        Guid tenantId,
        Guid customerId,
        CustomerMovementFilter filter,
        CancellationToken ct = default
    ) => Scope(tenantId, customerId, filter).CountAsync(PossibleDuplicate(tenantId, customerId), ct);

    public async Task<IReadOnlyList<FinancialMovementView>> ListLargestAsync(
        Guid tenantId,
        Guid customerId,
        CustomerMovementFilter filter,
        string currency,
        int take,
        CancellationToken ct = default
    ) =>
        await Counted(tenantId, customerId, filter)
            .Where(m => m.Currency == currency)
            .OrderByDescending(m => m.Amount)
            .ThenBy(m => m.Id)
            .Take(take)
            .Select(FinancialMovementProjections.ToView)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<MovementPeriodView>> ListPeriodsAsync(
        Guid tenantId,
        Guid customerId,
        CancellationToken ct = default
    ) =>
        await OfCustomer(tenantId, customerId)
            .GroupBy(m => new { m.TransactionDate.Year, m.TransactionDate.Month })
            .OrderBy(g => g.Key.Year)
            .ThenBy(g => g.Key.Month)
            .Select(g => new MovementPeriodView(g.Key.Year, g.Key.Month, g.Count()))
            .ToListAsync(ct);

    public async Task<IReadOnlyList<CustomerStatementView>> ListStatementsAsync(
        Guid tenantId,
        Guid customerId,
        CancellationToken ct = default
    )
    {
        var documents = await (
            from document in db.ImportDocuments.IgnoreQueryFilters().AsNoTracking()
            join batch in db.ImportBatches.IgnoreQueryFilters().AsNoTracking() on document.BatchId equals batch.Id
            where batch.TenantId == tenantId && batch.CustomerId == customerId
            orderby batch.CreatedAtUtc descending, document.Id
            select new
            {
                document.Id,
                document.BatchId,
                document.FileId,
                document.Status,
                document.FailureReason,
                document.UpdatedAtUtc,
                batch.CreatedAtUtc,
                batch.Source,
                document.InstitutionName,
                document.AccountLast4,
                document.AccountType,
                document.StatementStart,
                document.StatementEnd,
                document.ReviewReason,
                document.UnreadPages,
                document.DiscardedSuggestions,
                // Con una reserva de cupo el modelo ya se llamó: reintentar sería cobrar dos veces.
                Attempted = db
                    .AiProcessingReservations.IgnoreQueryFilters()
                    .Any(r => r.TenantId == tenantId && r.ImportDocumentId == document.Id),
            }
        ).ToListAsync(ct);

        var read = await OfCustomer(tenantId, customerId)
            .GroupBy(m => m.ImportDocumentId)
            .Select(g => new
            {
                DocumentId = g.Key,
                Count = g.Count(),
                First = g.Min(m => m.TransactionDate),
                Last = g.Max(m => m.TransactionDate),
                Pages = g.Max(m => m.SourcePage),
            })
            .ToDictionaryAsync(r => r.DocumentId, ct);

        return documents
            .Select(d =>
            {
                var movements = read.GetValueOrDefault(d.Id);
                return new CustomerStatementView(
                    d.Id,
                    d.BatchId,
                    d.FileId,
                    d.Status,
                    d.FailureReason,
                    d.UpdatedAtUtc,
                    d.CreatedAtUtc,
                    d.Source,
                    movements?.Count ?? 0,
                    movements?.First,
                    movements?.Last,
                    d.InstitutionName,
                    d.AccountLast4,
                    d.AccountType,
                    d.StatementStart,
                    d.StatementEnd,
                    d.ReviewReason,
                    d.UnreadPages,
                    d.DiscardedSuggestions,
                    ImportDocument.IsRetryable(d.Status, d.FailureReason) && !d.Attempted,
                    movements?.Pages ?? 0
                );
            })
            .ToArray();
    }

    public async Task<PagedResult<FinancialMovementView>> ListMovementsAsync(
        Guid tenantId,
        Guid customerId,
        CustomerMovementFilter filter,
        MovementSort sort,
        int page,
        int pageSize,
        CancellationToken ct = default
    )
    {
        var query = Scope(tenantId, customerId, filter);
        var total = await query.CountAsync(ct);
        var items = await Sorted(query, sort)
            .ThenBy(m => m.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(FinancialMovementProjections.ToView)
            .ToListAsync(ct);
        var ids = items.Select(i => i.Id).ToArray();
        var flagged = await FlaggedAsync(
            items,
            OfCustomer(tenantId, customerId).Where(m => ids.Contains(m.Id)),
            tenantId,
            customerId,
            ct
        );
        return new PagedResult<FinancialMovementView>(flagged, page, pageSize, total);
    }

    public async Task<IReadOnlyList<FinancialMovementView>> ListForExportAsync(
        Guid tenantId,
        Guid customerId,
        CustomerMovementFilter filter,
        MovementSort sort,
        int take,
        CancellationToken ct = default
    )
    {
        var scope = Scope(tenantId, customerId, filter);
        var rows = await Sorted(scope, sort)
            .ThenBy(m => m.Id)
            .Take(take)
            .Select(FinancialMovementProjections.ToView)
            .ToListAsync(ct);
        return await FlaggedAsync(rows, scope, tenantId, customerId, ct);
    }

    // La marca no se guarda: se calcula al leer, así desaparece sola cuando la copia se excluye o se corrige.
    private async Task<IReadOnlyList<FinancialMovementView>> FlaggedAsync(
        IReadOnlyList<FinancialMovementView> views,
        IQueryable<FinancialMovement> rows,
        Guid tenantId,
        Guid customerId,
        CancellationToken ct
    )
    {
        if (views.Count == 0)
            return views;
        var ids = (
            await rows.Where(PossibleDuplicate(tenantId, customerId)).Select(m => m.Id).ToListAsync(ct)
        ).ToHashSet();
        return ids.Count == 0
            ? views
            : views.Select(v => ids.Contains(v.Id) ? v with { PossibleDuplicate = true } : v).ToArray();
    }

    // Mismo día, monto, sentido, moneda y texto en OTRO estado de cuenta del cliente. Dos cargos iguales en el mismo
    // estado son reales, y un movimiento excluido ya no suma: ninguno de los dos casos se marca.
    private Expression<Func<FinancialMovement, bool>> PossibleDuplicate(Guid tenantId, Guid customerId) =>
        m =>
            m.ReviewStatus != MovementReviewStatus.Excluded
            && db.FinancialMovements.IgnoreQueryFilters()
                .Any(o =>
                    o.TenantId == tenantId
                    && o.CustomerId == customerId
                    && o.ImportDocumentId != m.ImportDocumentId
                    && o.ReviewStatus != MovementReviewStatus.Excluded
                    && o.TransactionDate == m.TransactionDate
                    && o.Amount == m.Amount
                    && o.Direction == m.Direction
                    && o.Currency == m.Currency
                    && o.Description.ToLower() == m.Description.ToLower()
                );

    private static Expression<Func<FinancialMovement, bool>> Not(Expression<Func<FinancialMovement, bool>> rule) =>
        Expression.Lambda<Func<FinancialMovement, bool>>(Expression.Not(rule.Body), rule.Parameters);

    private static IOrderedQueryable<FinancialMovement> Sorted(
        IQueryable<FinancialMovement> query,
        MovementSort sort
    ) =>
        (sort.Field, sort.Descending) switch
        {
            (MovementSortField.Amount, false) => query.OrderBy(m => m.Amount),
            (MovementSortField.Amount, true) => query.OrderByDescending(m => m.Amount),
            (MovementSortField.Description, false) => query.OrderBy(m => m.Description),
            (MovementSortField.Description, true) => query.OrderByDescending(m => m.Description),
            (MovementSortField.Category, false) => query.OrderBy(m => m.SuggestedCategory),
            (MovementSortField.Category, true) => query.OrderByDescending(m => m.SuggestedCategory),
            (_, false) => query.OrderBy(m => m.TransactionDate),
            _ => query.OrderByDescending(m => m.TransactionDate),
        };

    private IQueryable<FinancialMovement> OfCustomer(Guid tenantId, Guid customerId) =>
        db
            .FinancialMovements.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(m => m.TenantId == tenantId && m.CustomerId == customerId);

    // Lo que suma: un movimiento excluido se conserva y se ve, pero queda fuera de los totales.
    private IQueryable<FinancialMovement> Counted(Guid tenantId, Guid customerId, CustomerMovementFilter filter) =>
        Scope(tenantId, customerId, filter).Where(m => m.ReviewStatus != MovementReviewStatus.Excluded);

    private IQueryable<FinancialMovement> Scope(Guid tenantId, Guid customerId, CustomerMovementFilter filter)
    {
        var query = OfCustomer(tenantId, customerId);
        if (filter.From is { } from)
            query = query.Where(m => m.TransactionDate >= from);
        if (filter.To is { } to)
            query = query.Where(m => m.TransactionDate <= to);
        if (filter.DocumentId is { } documentId)
            query = query.Where(m => m.ImportDocumentId == documentId);
        if (filter.BatchId is { } batchId)
            query = query.Where(m =>
                db.ImportDocuments.IgnoreQueryFilters()
                    .Any(d => d.Id == m.ImportDocumentId && d.BatchId == batchId && d.TenantId == tenantId)
            );
        if (filter.Account is { } account)
        {
            // Sin cuenta identificada = documentos sin últimos 4 (también los anteriores a guardarlos).
            var last4 = account == CustomerMovementFilter.UnidentifiedAccount ? null : account;
            query = query.Where(m =>
                db.ImportDocuments.IgnoreQueryFilters()
                    .Any(d => d.Id == m.ImportDocumentId && d.TenantId == tenantId && d.AccountLast4 == last4)
            );
        }
        if (filter.Category is { } category)
        {
            // La categoría es la leída: entran todos los textos guardados que se leen así.
            var stored =
                category == MovementCategories.Uncategorized
                    ? MovementCategories.Recognized
                    : MovementCategories.StoredAs(category);
            // Una categoría propia tiene nombre: no cuenta como sin categoría.
            query =
                category == MovementCategories.Uncategorized
                    ? query.Where(m =>
                        !stored.Contains(m.SuggestedCategory.ToLower())
                        && !m.SuggestedCategory.StartsWith(MovementCategories.OwnMarker)
                    )
                    : query.Where(m => stored.Contains(m.SuggestedCategory.ToLower()));
        }
        if (filter.Direction is { } direction)
            query = query.Where(m => m.Direction == direction);
        if (filter.Status is { } status)
            query = query.Where(m => m.ReviewStatus == status);
        if (filter.Currency is { } currency)
            query = query.Where(m => m.Currency == currency);
        if (filter.PossibleDuplicate is { } flagged)
        {
            var duplicate = PossibleDuplicate(tenantId, customerId);
            query = query.Where(flagged ? duplicate : Not(duplicate));
        }
        if (filter.Search is { } search)
        {
            var named = MovementCategories.StoredMatching(search);
            query = query.Where(m =>
                m.Description.ToLower().Contains(search)
                || m.SuggestedCategory.ToLower().Contains(search)
                || named.Contains(m.SuggestedCategory.ToLower())
                // También por importe, tal como se lee en la tabla.
                || m.Amount.ToString().Contains(search)
            );
        }
        return query;
    }
}
