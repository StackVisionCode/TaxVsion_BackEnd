using TaxVision.FinancialInsights.Domain.Imports;

namespace TaxVision.FinancialInsights.Application.Imports;

/// <summary>Análisis de un cliente: todas sus importaciones juntas. Nada se guarda: se calcula al leer.</summary>
public sealed record CustomerInsightsSummaryView(
    Guid CustomerId,
    string? CustomerDisplayName,
    IReadOnlyList<CurrencyInsightsView> Currencies,
    ReviewProgressView Review,
    IReadOnlyList<CustomerStatementView> Statements,
    IReadOnlyList<MovementPeriodView> Periods
);

/// <summary>Totales de una moneda; las monedas nunca se suman entre sí. Los movimientos excluidos no suman.</summary>
/// <param name="IncomeCount">Cuántos movimientos son entradas.</param>
/// <param name="ExpenseCount">Cuántos movimientos son salidas.</param>
public sealed record CurrencyInsightsView(
    string Currency,
    decimal Income,
    decimal Expenses,
    decimal Net,
    int MovementCount,
    IReadOnlyList<CategoryTotalView> Categories,
    IReadOnlyList<DailyTotalView> Days,
    IReadOnlyList<FinancialMovementView> LargestMovements,
    int IncomeCount = 0,
    int ExpenseCount = 0
);

public sealed record CategoryTotalView(string Category, decimal Income, decimal Expenses, int MovementCount);

public sealed record DailyTotalView(DateOnly Date, decimal Income, decimal Expenses);

/// <param name="PossibleDuplicates">Movimientos que también están, iguales, en otro estado de cuenta del cliente.</param>
public sealed record ReviewProgressView(
    int Total,
    int NeedsReview,
    int Reviewed,
    int Excluded,
    int PossibleDuplicates = 0
);

/// <summary>Mes con movimientos del cliente, sin importar el filtro.</summary>
public sealed record MovementPeriodView(int Year, int Month, int MovementCount);

/// <summary>Un estado de cuenta del cliente: el periodo que cubren sus movimientos y lo que declara de sí mismo.</summary>
/// <param name="PagesRead">Página más alta de la que salió un movimiento.</param>
public sealed record CustomerStatementView(
    Guid DocumentId,
    Guid BatchId,
    Guid FileId,
    ImportDocumentStatus Status,
    string? FailureReason,
    DateTime UpdatedAtUtc,
    DateTime ImportedAtUtc,
    ImportBatchSource Source,
    int MovementCount,
    DateOnly? FirstTransactionDate,
    DateOnly? LastTransactionDate,
    string? InstitutionName = null,
    string? AccountLast4 = null,
    string? AccountType = null,
    DateOnly? StatementStart = null,
    DateOnly? StatementEnd = null,
    string? ReviewReason = null,
    int UnreadPages = 0,
    int DiscardedSuggestions = 0,
    bool CanRetry = false,
    int PagesRead = 0
)
{
    // No nombra al proveedor que analiza los estados de cuenta.
    public string? FailureReason { get; init; } = ImportFailureReasons.ForResponse(FailureReason);
}
