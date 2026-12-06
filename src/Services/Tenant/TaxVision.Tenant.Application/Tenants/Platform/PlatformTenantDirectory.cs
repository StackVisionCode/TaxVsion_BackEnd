using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Tenant.Application.Platform;
using TaxVision.Tenant.Domain.Enums;
using Wolverine;

namespace TaxVision.Tenant.Application.Tenants.Platform;

/// <summary>Filtros del directorio de oficinas (V2-F5-L03). Todos opcionales.</summary>
public sealed record PlatformTenantFilter(
    string? Search = null,
    EnumTenantStatus.TenantStatus? Status = null,
    string? CommercialStatus = null,
    string? PlanCode = null,
    bool? BillingHeld = null,
    DateTime? CreatedFromUtc = null,
    DateTime? CreatedToUtc = null,
    string? Sort = null,
    IReadOnlyList<Guid>? Ids = null
);

public static class PlatformTenantFilterLimits
{
    public const int MaxIds = 100;
}

/// <summary>Una oficina en el directorio: solo metadatos de la oficina, nunca datos de sus clientes.</summary>
public sealed record PlatformTenantListItem(
    Guid Id,
    string Name,
    string Subdomain,
    string Status,
    string? CommercialStatus,
    string? PlanCode,
    bool BillingHeld,
    DateTime? BillingHeldAtUtc,
    DateTime CreatedAtUtc,
    string DefaultTimeZoneId,
    long Version
);

public sealed record PlatformTenantPage(IReadOnlyList<PlatformTenantListItem> Items, int Total, int Page, int PageSize);

public sealed record ListPlatformTenantsQuery(PlatformTenantFilter Filter, int Page = 1, int PageSize = 25);

public static class PlatformTenantSorts
{
    public const string Default = "name";

    public static readonly IReadOnlySet<string> Allowed = new HashSet<string>(StringComparer.Ordinal)
    {
        "name",
        "-name",
        "subdomain",
        "-subdomain",
        "created",
        "-created",
    };
}

public static class ListPlatformTenantsHandler
{
    public const int MaxPageSize = 100;

    public static async Task<Result<PlatformTenantPage>> Handle(
        ListPlatformTenantsQuery query,
        IPlatformTenantReader reader,
        CancellationToken ct
    )
    {
        if (query.Page < 1 || query.PageSize is < 1 or > MaxPageSize)
            return Result.Failure<PlatformTenantPage>(
                new Error("Tenant.Pagination", $"Page must be at least 1 and size between 1 and {MaxPageSize}.")
            );

        var filter = PlatformTenantFilters.Validate(query.Filter);
        if (filter.IsFailure)
            return Result.Failure<PlatformTenantPage>(filter.Error);

        return Result.Success(await reader.ListAsync(filter.Value, query.Page, query.PageSize, ct));
    }
}

internal static class PlatformTenantFilters
{
    public static Result<PlatformTenantFilter> Validate(PlatformTenantFilter filter)
    {
        var sort = string.IsNullOrWhiteSpace(filter.Sort) ? PlatformTenantSorts.Default : filter.Sort.Trim();
        if (!PlatformTenantSorts.Allowed.Contains(sort))
            return Result.Failure<PlatformTenantFilter>(
                new Error("Tenant.Sort", "Sort must be one of: name, subdomain, created (prefix - for descending).")
            );

        // Solo para nombrar las oficinas de una página: como mucho una página máxima.
        if (filter.Ids is { Count: > PlatformTenantFilterLimits.MaxIds })
            return Result.Failure<PlatformTenantFilter>(
                new Error("Tenant.Ids", $"At most {PlatformTenantFilterLimits.MaxIds} office ids per request.")
            );

        if (filter.CreatedFromUtc > filter.CreatedToUtc)
            return Result.Failure<PlatformTenantFilter>(
                new Error("Tenant.CreatedRange", "The start date must be before the end date.")
            );

        return Result.Success(
            filter with
            {
                Search = string.IsNullOrWhiteSpace(filter.Search) ? null : filter.Search.Trim(),
                CommercialStatus = string.IsNullOrWhiteSpace(filter.CommercialStatus)
                    ? null
                    : filter.CommercialStatus.Trim(),
                PlanCode = string.IsNullOrWhiteSpace(filter.PlanCode) ? null : filter.PlanCode.Trim(),
                Sort = sort,
            }
        );
    }
}

/// <summary>CSV del directorio con los mismos filtros. Se audita como lectura sensible del operador.</summary>
public sealed record ExportPlatformTenantsCommand(PlatformTenantFilter Filter, PlatformOperatorStamp? Operator = null);

public sealed record PlatformTenantExport(
    IReadOnlyList<string> Headers,
    IReadOnlyList<IReadOnlyList<string?>> Rows,
    string FileName
);

public static class ExportPlatformTenantsHandler
{
    public const int MaxRows = 10_000;

    private static readonly string[] Headers =
    [
        "Id",
        "Name",
        "Subdomain",
        "Status",
        "CommercialStatus",
        "Plan",
        "BillingHeld",
        "BillingHeldAtUtc",
        "CreatedAtUtc",
        "TimeZone",
    ];

    public static async Task<Result<PlatformTenantExport>> Handle(
        ExportPlatformTenantsCommand command,
        IPlatformTenantReader reader,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        TimeProvider clock,
        CancellationToken ct
    )
    {
        var filter = PlatformTenantFilters.Validate(command.Filter);
        if (filter.IsFailure)
            return Result.Failure<PlatformTenantExport>(filter.Error);

        // Uno de más para saber si se pasó del tope.
        var items = await reader.ListForExportAsync(filter.Value, MaxRows + 1, ct);
        if (items.Count > MaxRows)
            return Result.Failure<PlatformTenantExport>(
                new Error("Tenant.ExportTooLarge", $"Narrow the filters: the export is limited to {MaxRows} offices.")
            );

        var value = filter.Value;
        var audit = TenantOperatorAudit.Build(
            command.Operator,
            new PlatformOperatorAction(TenantOperatorAudit.DirectoryExported, "TenantDirectory", "export")
            {
                IsSensitiveRead = true,
                After = new
                {
                    rows = items.Count,
                    status = value.Status?.ToString(),
                    commercialStatus = value.CommercialStatus,
                    plan = value.PlanCode,
                    billingHeld = value.BillingHeld,
                    createdFromUtc = value.CreatedFromUtc,
                    createdToUtc = value.CreatedToUtc,
                    hasSearch = value.Search is not null,
                },
            }
        );
        if (audit.IsFailure)
            return Result.Failure<PlatformTenantExport>(audit.Error);

        await unitOfWork.SaveChangesAsync(ct);
        await TenantOperatorAudit.PublishAsync(bus, audit.Value);

        var rows = items
            .Select(i =>
                (IReadOnlyList<string?>)
                    [
                        i.Id.ToString(),
                        Cell(i.Name),
                        i.Subdomain,
                        i.Status,
                        i.CommercialStatus,
                        Cell(i.PlanCode),
                        i.BillingHeld ? "true" : "false",
                        i.BillingHeldAtUtc?.ToString("O"),
                        i.CreatedAtUtc.ToString("O"),
                        i.DefaultTimeZoneId,
                    ]
            )
            .ToList();
        var stamp = clock.GetUtcNow().UtcDateTime.ToString("yyyyMMdd-HHmmss");
        return Result.Success(new PlatformTenantExport(Headers, rows, $"offices-{stamp}.csv"));
    }

    // Un nombre que empieza con =, +, - o @ se volvería fórmula en Excel.
    private static string? Cell(string? value) =>
        value is { Length: > 0 } && "=+-@".Contains(value[0]) ? "'" + value : value;
}
