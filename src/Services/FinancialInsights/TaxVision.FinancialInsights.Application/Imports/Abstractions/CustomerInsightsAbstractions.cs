using BuildingBlocks.Common;
using TaxVision.FinancialInsights.Application.Imports.Queries;
using TaxVision.FinancialInsights.Domain.Imports;

namespace TaxVision.FinancialInsights.Application.Imports.Abstractions;

/// <summary>
/// Lecturas del análisis por cliente, siempre con tenant y cliente explícitos. Las sumas se hacen en la base
/// con decimal; los totales por día, categoría y mayores movimientos dejan fuera lo excluido.
/// </summary>
public interface ICustomerInsightsReader
{
    Task<IReadOnlyList<MovementDayTotal>> TotalsByDayAsync(
        Guid tenantId,
        Guid customerId,
        CustomerMovementFilter filter,
        CancellationToken ct = default
    );

    Task<IReadOnlyList<MovementCategoryTotal>> TotalsByCategoryAsync(
        Guid tenantId,
        Guid customerId,
        CustomerMovementFilter filter,
        CancellationToken ct = default
    );

    Task<IReadOnlyList<MovementStatusCount>> CountByStatusAsync(
        Guid tenantId,
        Guid customerId,
        CustomerMovementFilter filter,
        CancellationToken ct = default
    );

    /// <summary>
    /// Movimientos del filtro que están iguales (día, monto, sentido, moneda y texto) en otro estado de cuenta del
    /// cliente. Los excluidos no cuentan.
    /// </summary>
    Task<int> CountPossibleDuplicatesAsync(
        Guid tenantId,
        Guid customerId,
        CustomerMovementFilter filter,
        CancellationToken ct = default
    );

    Task<IReadOnlyList<FinancialMovementView>> ListLargestAsync(
        Guid tenantId,
        Guid customerId,
        CustomerMovementFilter filter,
        string currency,
        int take,
        CancellationToken ct = default
    );

    Task<IReadOnlyList<MovementPeriodView>> ListPeriodsAsync(
        Guid tenantId,
        Guid customerId,
        CancellationToken ct = default
    );

    Task<IReadOnlyList<CustomerStatementView>> ListStatementsAsync(
        Guid tenantId,
        Guid customerId,
        CancellationToken ct = default
    );

    Task<PagedResult<FinancialMovementView>> ListMovementsAsync(
        Guid tenantId,
        Guid customerId,
        CustomerMovementFilter filter,
        MovementSort sort,
        int page,
        int pageSize,
        CancellationToken ct = default
    );

    /// <summary>Los movimientos filtrados y ordenados, sin paginar, hasta <paramref name="take"/> filas.</summary>
    Task<IReadOnlyList<FinancialMovementView>> ListForExportAsync(
        Guid tenantId,
        Guid customerId,
        CustomerMovementFilter filter,
        MovementSort sort,
        int take,
        CancellationToken ct = default
    );
}

public sealed record MovementDayTotal(string Currency, DateOnly Date, string Direction, decimal Total, int Count);

public sealed record MovementCategoryTotal(
    string Currency,
    string Category,
    string Direction,
    decimal Total,
    int Count
);

public sealed record MovementStatusCount(MovementReviewStatus Status, int Count);
