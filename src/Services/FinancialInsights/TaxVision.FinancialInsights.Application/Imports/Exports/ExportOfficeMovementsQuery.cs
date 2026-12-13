using System.Globalization;
using BuildingBlocks.Common;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using Microsoft.Extensions.Logging;
using TaxVision.FinancialInsights.Application.Imports.Abstractions;
using TaxVision.FinancialInsights.Domain.Imports;
using static BuildingBlocks.Common.OfficeExportCells;

namespace TaxVision.FinancialInsights.Application.Imports.Exports;

/// <summary>
/// CP-08 (D-45): los movimientos financieros de todos los clientes de la oficina del token, para el TenantAdmin
/// (también con la oficina cerrada o bloqueada). De la cuenta solo salen los últimos 4 dígitos.
/// </summary>
public sealed record ExportOfficeMovementsQuery(Guid TenantId, Guid RequestedByUserId, string CorrelationId);

public sealed record OfficeMovementExportRow(
    Guid Id,
    Guid CustomerId,
    string? CustomerName,
    DateOnly TransactionDate,
    string Description,
    string Direction,
    decimal Amount,
    string Currency,
    string Category,
    MovementReviewStatus ReviewStatus,
    int SourcePage,
    string? InstitutionName,
    string? AccountLast4,
    DateTime CreatedAtUtc,
    DateTime? LastEditedAtUtc
);

/// <summary>Lectura de los movimientos de una oficina, sin filtro de asignación.</summary>
public interface IOfficeMovementsExportReader
{
    Task<int> CountAsync(Guid tenantId, CancellationToken ct = default);

    /// <summary>Página de movimientos en orden de creación.</summary>
    Task<IReadOnlyList<OfficeMovementExportRow>> ReadPageAsync(
        Guid tenantId,
        int pageIndex,
        int pageSize,
        CancellationToken ct = default
    );
}

public static class OfficeMovementsExportErrors
{
    public static readonly Error TooLarge = new(
        "Export.TooLarge",
        "The office has more financial transactions than one export can hold. Contact support to get the full export."
    );
}

public static class ExportOfficeMovementsHandler
{
    public const int MaxRows = 500_000;
    public const int PageSize = 2_000;

    public static readonly IReadOnlyList<string> Headers =
    [
        "Transaction ID",
        "Customer ID",
        "Customer",
        "Date",
        "Description",
        "Direction",
        "Amount",
        "Currency",
        "Category",
        "Review status",
        "Institution",
        "Account (last 4)",
        "Source page",
        "Imported at (UTC)",
        "Edited at (UTC)",
    ];

    public static async Task<Result<OfficeDataExport>> Handle(
        ExportOfficeMovementsQuery query,
        IOfficeMovementsExportReader reader,
        IMovementExportRecordRepository exports,
        IUnitOfWork unitOfWork,
        ILogger<ExportOfficeMovementsQuery> logger,
        CancellationToken ct
    )
    {
        var total = await reader.CountAsync(query.TenantId, ct);
        if (total > MaxRows)
        {
            Audit(logger, query, "denied.too_large", total);
            return Result.Failure<OfficeDataExport>(OfficeMovementsExportErrors.TooLarge);
        }

        var rows = new List<IReadOnlyList<string?>>(total);
        for (var pageIndex = 0; ; pageIndex++)
        {
            var page = await reader.ReadPageAsync(query.TenantId, pageIndex, PageSize, ct);
            rows.AddRange(page.Select(Row));
            if (rows.Count > MaxRows)
            {
                Audit(logger, query, "denied.too_large", rows.Count);
                return Result.Failure<OfficeDataExport>(OfficeMovementsExportErrors.TooLarge);
            }
            if (page.Count < PageSize)
                break;
        }

        // Rastro de la descarga como las de un cliente (F3-02); sin cliente porque es de toda la oficina.
        await exports.AddAsync(
            MovementExportRecord.Record(
                query.TenantId,
                Guid.Empty,
                query.RequestedByUserId,
                rows.Count,
                null,
                null,
                DateTime.UtcNow
            ),
            ct
        );
        await unitOfWork.SaveChangesAsync(ct);
        Audit(logger, query, "granted", rows.Count);

        return Result.Success(
            new OfficeDataExport(
                "financial-transactions",
                [new OfficeExportTable("financial-transactions.csv", Headers, rows)]
            )
        );
    }

    private static IReadOnlyList<string?> Row(OfficeMovementExportRow row) =>
        [
            row.Id.ToString(),
            Id(row.CustomerId),
            Text(row.CustomerName),
            row.TransactionDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            Text(row.Description),
            row.Direction == FinancialMovement.Credit ? "Income" : "Expense",
            row.Amount.ToString("0.00##", CultureInfo.InvariantCulture),
            row.Currency,
            Text(row.Category),
            row.ReviewStatus switch
            {
                MovementReviewStatus.Reviewed => "Reviewed",
                MovementReviewStatus.Excluded => "Excluded",
                _ => "Needs review",
            },
            Text(row.InstitutionName),
            row.AccountLast4 is { Length: <= 4 } last4 ? last4 : null,
            Number(row.SourcePage),
            Utc(row.CreatedAtUtc),
            Utc(row.LastEditedAtUtc),
        ];

    // Auditoría de la descarga: quién, de qué oficina, resultado y cuántas filas; nunca el contenido.
    private static void Audit(ILogger logger, ExportOfficeMovementsQuery query, string outcome, int rows) =>
        logger.LogInformation(
            "Office export {Export} by user {UserId} of tenant {TenantId}: {Outcome}, {Rows} rows (correlation {CorrelationId}).",
            "financial.movements",
            query.RequestedByUserId,
            query.TenantId,
            outcome,
            rows,
            query.CorrelationId
        );
}
