using System.Globalization;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using Microsoft.Extensions.Options;
using TaxVision.FinancialInsights.Application.Imports.Abstractions;
using TaxVision.FinancialInsights.Domain.Imports;

namespace TaxVision.FinancialInsights.Application.Imports.Queries;

/// <summary>Movimientos de un cliente para descargar: mismos filtros y orden que la tabla, sin paginar.</summary>
public sealed record ExportCustomerMovementsQuery(
    Guid TenantId,
    Guid UserId,
    Guid CustomerId,
    bool CanViewAllCustomers,
    CustomerMovementFilter Filter,
    string? Sort
);

/// <summary>Contenido del CSV: la API lo escribe con BOM y fin de línea CRLF.</summary>
public sealed record CustomerMovementsExport(
    string FileName,
    IReadOnlyList<string> Headers,
    IReadOnlyList<IReadOnlyList<string?>> Rows
);

public static class ExportCustomerMovementsHandler
{
    /// <summary>Tope técnico del archivo. Por encima se pide acotar; nunca se corta en silencio.</summary>
    public const int MaxRows = 50_000;

    public static readonly IReadOnlyList<string> Headers =
    [
        "Date",
        "Description",
        "Direction",
        "Amount",
        "Currency",
        "Category",
        "Review status",
        "Source page",
        "Edited",
        "Possible duplicate",
    ];

    public static async Task<Result<CustomerMovementsExport>> Handle(
        ExportCustomerMovementsQuery query,
        ICustomerInsightsReader insights,
        IFinancialAccessReader access,
        IOptions<FinancialCustomerVisibilityOptions> visibility,
        IMovementExportRecordRepository exports,
        IUnitOfWork unitOfWork,
        CancellationToken ct
    )
    {
        var scope = await CustomerInsightsScope.ResolveAsync(
            query.TenantId,
            query.UserId,
            query.CustomerId,
            query.CanViewAllCustomers,
            query.Filter,
            access,
            visibility,
            ct
        );
        if (scope.IsFailure)
            return Result.Failure<CustomerMovementsExport>(scope.Error);
        if (MovementSort.Parse(query.Sort) is not { } sort)
            return Result.Failure<CustomerMovementsExport>(FinancialInsightsErrors.MovementInvalidFilter);

        var filter = scope.Value.Filter;
        // Una fila de más basta para saber que el archivo no cabe.
        var movements = await insights.ListForExportAsync(
            query.TenantId,
            query.CustomerId,
            filter,
            sort,
            MaxRows + 1,
            ct
        );
        if (movements.Count > MaxRows)
            return Result.Failure<CustomerMovementsExport>(FinancialInsightsErrors.MovementExportTooLarge);

        // F3-02 (SP-35): queda quién bajó qué cliente y cuántas filas, antes de entregar el archivo.
        await exports.AddAsync(
            MovementExportRecord.Record(
                query.TenantId,
                query.CustomerId,
                query.UserId,
                movements.Count,
                filter.From,
                filter.To,
                DateTime.UtcNow
            ),
            ct
        );
        await unitOfWork.SaveChangesAsync(ct);

        return Result.Success(new CustomerMovementsExport(FileName(filter), Headers, movements.Select(Row).ToArray()));
    }

    // El nombre del archivo lleva las fechas del filtro, nunca el nombre del cliente.
    private static string FileName(CustomerMovementFilter filter) =>
        "financial-transactions"
        + (filter.From is { } from ? $"-from-{Day(from)}" : "")
        + (filter.To is { } to ? $"-to-{Day(to)}" : "")
        + ".csv";

    private static IReadOnlyList<string?> Row(FinancialMovementView movement) =>
        [
            Day(movement.TransactionDate),
            Text(movement.Description),
            movement.Direction == FinancialMovement.Credit ? "Income" : "Expense",
            movement.Amount.ToString("0.00##", CultureInfo.InvariantCulture),
            movement.Currency,
            Text(movement.SuggestedCategory),
            movement.ReviewStatus switch
            {
                MovementReviewStatus.Reviewed => "Reviewed",
                MovementReviewStatus.Excluded => "Excluded",
                _ => "Needs review",
            },
            movement.SourcePage.ToString(CultureInfo.InvariantCulture),
            movement.LastEditedAtUtc is null ? "No" : "Yes",
            movement.PossibleDuplicate ? "Yes" : "No",
        ];

    private static string Day(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    // El texto viene de un estado de cuenta: si empieza como fórmula, la hoja de cálculo lo abre como texto.
    private static string Text(string value) =>
        value.Length > 0 && value[0] is '=' or '+' or '-' or '@' or '\t' or '\r' ? "'" + value : value;
}
