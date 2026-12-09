using BuildingBlocks.Common;
using BuildingBlocks.Results;
using Microsoft.Extensions.Options;
using TaxVision.FinancialInsights.Application.Imports.Abstractions;
using TaxVision.FinancialInsights.Domain.Imports;
using TaxVision.FinancialInsights.Domain.Projections;

namespace TaxVision.FinancialInsights.Application.Imports.Queries;

/// <summary>Filtros comunes del análisis por cliente. Un campo nulo no filtra.</summary>
public sealed record CustomerMovementFilter(
    DateOnly? From = null,
    DateOnly? To = null,
    Guid? BatchId = null,
    Guid? DocumentId = null,
    string? Category = null,
    string? Direction = null,
    MovementReviewStatus? Status = null,
    string? Search = null,
    string? Currency = null,
    string? Account = null,
    bool? PossibleDuplicate = null
)
{
    public const int MaxSearchLength = 100;

    /// <summary>Valor del filtro de cuenta para los estados sin cuenta identificada.</summary>
    public const string UnidentifiedAccount = "unidentified";

    /// <summary>Recorta textos y rechaza lo que no tiene sentido (rango invertido, categoría, dirección, moneda o cuenta inválidas).</summary>
    public Result<CustomerMovementFilter> Normalize()
    {
        // La categoría del filtro es la que se ve: un nombre del catálogo o una categoría propia de la oficina.
        string? category = null;
        var categoryKnown = string.IsNullOrWhiteSpace(Category) || MovementCategories.TryGet(Category, out category);
        if (!categoryKnown && OfficeCategory.CleanName(Category) is { IsSuccess: true } own)
        {
            category = own.Value;
            categoryKnown = true;
        }
        var search = Clean(Search, MaxSearchLength)?.ToLowerInvariant();
        var currency = Clean(Currency, int.MaxValue)?.ToUpperInvariant();
        var direction = Clean(Direction, int.MaxValue);
        // La cuenta se elige por sus últimos 4 dígitos, lo único que se guarda de ella.
        var account = Clean(Account, int.MaxValue)?.ToLowerInvariant();
        if (
            !categoryKnown
            || (From is { } from && To is { } to && from > to)
            || direction is not (null or FinancialMovement.Credit or FinancialMovement.Debit)
            || (currency is not null && (currency.Length != 3 || !currency.All(char.IsAsciiLetter)))
            || (Status is { } status && !Enum.IsDefined(status))
            || !IsAccount(account)
        )
            return Result.Failure<CustomerMovementFilter>(FinancialInsightsErrors.MovementInvalidFilter);

        return Result.Success(
            this with
            {
                Category = category,
                Search = search,
                Currency = currency,
                Direction = direction,
                Account = account,
            }
        );
    }

    private static bool IsAccount(string? value) =>
        value is null or UnidentifiedAccount
        || (value.Length == StatementDetails.AccountDigitsKept && value.All(char.IsAsciiDigit));

    private static string? Clean(string? value, int max)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        var trimmed = value.Trim();
        return trimmed.Length > max ? trimmed[..max] : trimmed;
    }
}

public enum MovementSortField
{
    Date,
    Amount,
    Description,
    Category,
}

/// <summary>Orden de la tabla. Por omisión, lo más reciente primero. Un guion delante invierte el orden.</summary>
public sealed record MovementSort(MovementSortField Field, bool Descending)
{
    public static readonly MovementSort NewestFirst = new(MovementSortField.Date, true);

    public static MovementSort? Parse(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return NewestFirst;
        var text = value.Trim();
        var descending = text.StartsWith('-');
        var name = descending ? text[1..] : text;
        // Solo nombres: Enum.TryParse también aceptaría un número.
        return name.All(char.IsAsciiLetter) && Enum.TryParse<MovementSortField>(name, ignoreCase: true, out var field)
            ? new MovementSort(field, descending)
            : null;
    }
}

/// <summary>Resumen del análisis de un cliente: totales, categorías, días, revisión, estados y periodos.</summary>
public sealed record GetCustomerInsightsSummaryQuery(
    Guid TenantId,
    Guid UserId,
    Guid CustomerId,
    bool CanViewAllCustomers,
    CustomerMovementFilter Filter
);

public static class GetCustomerInsightsSummaryHandler
{
    public const int LargestMovements = 4;

    public static async Task<Result<CustomerInsightsSummaryView>> Handle(
        GetCustomerInsightsSummaryQuery query,
        ICustomerInsightsReader insights,
        IFinancialAccessReader access,
        IOptions<FinancialCustomerVisibilityOptions> visibility,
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
            return Result.Failure<CustomerInsightsSummaryView>(scope.Error);
        var (customer, filter) = scope.Value;

        var days = await insights.TotalsByDayAsync(query.TenantId, query.CustomerId, filter, ct);
        var categories = await insights.TotalsByCategoryAsync(query.TenantId, query.CustomerId, filter, ct);
        var statuses = await insights.CountByStatusAsync(query.TenantId, query.CustomerId, filter, ct);

        var currencies = new List<CurrencyInsightsView>();
        foreach (var currency in days.GroupBy(d => d.Currency).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var income = Sum(currency, FinancialMovement.Credit);
            var expenses = Sum(currency, FinancialMovement.Debit);
            currencies.Add(
                new CurrencyInsightsView(
                    currency.Key,
                    income,
                    expenses,
                    income - expenses,
                    currency.Sum(d => d.Count),
                    categories
                        .Where(c => c.Currency == currency.Key)
                        .GroupBy(c => c.Category)
                        .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
                        .Select(g => new CategoryTotalView(
                            g.Key,
                            g.Where(c => c.Direction == FinancialMovement.Credit).Sum(c => c.Total),
                            g.Where(c => c.Direction == FinancialMovement.Debit).Sum(c => c.Total),
                            g.Sum(c => c.Count)
                        ))
                        .ToArray(),
                    currency
                        .GroupBy(d => d.Date)
                        .OrderBy(g => g.Key)
                        .Select(g => new DailyTotalView(
                            g.Key,
                            Sum(g, FinancialMovement.Credit),
                            Sum(g, FinancialMovement.Debit)
                        ))
                        .ToArray(),
                    await insights.ListLargestAsync(
                        query.TenantId,
                        query.CustomerId,
                        filter,
                        currency.Key,
                        LargestMovements,
                        ct
                    ),
                    Count(currency, FinancialMovement.Credit),
                    Count(currency, FinancialMovement.Debit)
                )
            );
        }

        int OfStatus(MovementReviewStatus status) => statuses.Where(s => s.Status == status).Sum(s => s.Count);
        return Result.Success(
            new CustomerInsightsSummaryView(
                query.CustomerId,
                customer.DisplayName,
                currencies,
                new ReviewProgressView(
                    statuses.Sum(s => s.Count),
                    OfStatus(MovementReviewStatus.NeedsReview),
                    OfStatus(MovementReviewStatus.Reviewed),
                    OfStatus(MovementReviewStatus.Excluded),
                    await insights.CountPossibleDuplicatesAsync(query.TenantId, query.CustomerId, filter, ct)
                ),
                await insights.ListStatementsAsync(query.TenantId, query.CustomerId, ct),
                await insights.ListPeriodsAsync(query.TenantId, query.CustomerId, ct)
            )
        );
    }

    private static decimal Sum(IEnumerable<MovementDayTotal> rows, string direction) =>
        rows.Where(r => r.Direction == direction).Sum(r => r.Total);

    private static int Count(IEnumerable<MovementDayTotal> rows, string direction) =>
        rows.Where(r => r.Direction == direction).Sum(r => r.Count);
}

/// <summary>Movimientos de un cliente, paginados y ordenados en el servidor. Incluye los excluidos.</summary>
public sealed record ListCustomerMovementsQuery(
    Guid TenantId,
    Guid UserId,
    Guid CustomerId,
    bool CanViewAllCustomers,
    CustomerMovementFilter Filter,
    string? Sort,
    int Page,
    int PageSize
);

public static class ListCustomerMovementsHandler
{
    public static async Task<Result<PagedResult<FinancialMovementView>>> Handle(
        ListCustomerMovementsQuery query,
        ICustomerInsightsReader insights,
        IFinancialAccessReader access,
        IOptions<FinancialCustomerVisibilityOptions> visibility,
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
            return Result.Failure<PagedResult<FinancialMovementView>>(scope.Error);
        if (MovementSort.Parse(query.Sort) is not { } sort)
            return Result.Failure<PagedResult<FinancialMovementView>>(FinancialInsightsErrors.MovementInvalidFilter);

        return Result.Success(
            await insights.ListMovementsAsync(
                query.TenantId,
                query.CustomerId,
                scope.Value.Filter,
                sort,
                ImportPaging.Page(query.Page),
                ImportPaging.Size(query.PageSize),
                ct
            )
        );
    }
}

/// <summary>Lo común de las consultas por cliente: el cliente tiene que ser visible y el filtro válido.</summary>
internal static class CustomerInsightsScope
{
    public static async Task<
        Result<(CustomerDirectoryProjection Customer, CustomerMovementFilter Filter)>
    > ResolveAsync(
        Guid tenantId,
        Guid userId,
        Guid customerId,
        bool canViewAllCustomers,
        CustomerMovementFilter filter,
        IFinancialAccessReader access,
        IOptions<FinancialCustomerVisibilityOptions> visibility,
        CancellationToken ct
    )
    {
        // Lectura: también el análisis de un cliente desactivado. Uno no visible responde igual que uno inexistente.
        var customer = await ImportAccessRules.FindVisibleCustomerAsync(
            tenantId,
            userId,
            customerId,
            canViewAllCustomers,
            visibility.Value.Enabled,
            requireActive: false,
            access,
            ct
        );
        if (customer is null)
            return Result.Failure<(CustomerDirectoryProjection, CustomerMovementFilter)>(
                FinancialInsightsErrors.CustomerNotFound
            );

        var normalized = filter.Normalize();
        return normalized.IsFailure
            ? Result.Failure<(CustomerDirectoryProjection, CustomerMovementFilter)>(normalized.Error)
            : Result.Success((customer, normalized.Value));
    }
}
