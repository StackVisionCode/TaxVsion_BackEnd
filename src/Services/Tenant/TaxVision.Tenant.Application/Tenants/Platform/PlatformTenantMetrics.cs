using System.Globalization;
using BuildingBlocks.Results;

namespace TaxVision.Tenant.Application.Tenants.Platform;

/// <summary>V2-F6-L08: oficinas de clientes por estado y altas por mes (UTC). La de plataforma no cuenta.</summary>
public sealed record GetPlatformTenantMetricsQuery(int Months = 12);

public sealed record TenantStatusCountResponse(string Status, int Count);

public sealed record TenantMonthSignupsResponse(string Month, int Signups);

public sealed record PlatformTenantMetricsResponse(
    DateTime AsOfUtc,
    int Total,
    IReadOnlyList<TenantStatusCountResponse> ByStatus,
    IReadOnlyList<TenantMonthSignupsResponse> SignupsByMonth
);

/// <summary>Conteos de la consola sobre la tabla de oficinas; solo oficinas de clientes.</summary>
public interface IPlatformTenantMetricsReader
{
    Task<IReadOnlyDictionary<string, int>> CountByStatusAsync(CancellationToken ct = default);

    /// <summary>Altas por mes (clave yyyy-MM) desde <paramref name="fromUtc"/>.</summary>
    Task<IReadOnlyDictionary<string, int>> CountSignupsByMonthAsync(DateTime fromUtc, CancellationToken ct = default);
}

public static class GetPlatformTenantMetricsHandler
{
    public const int MaxMonths = 24;

    public static async Task<Result<PlatformTenantMetricsResponse>> Handle(
        GetPlatformTenantMetricsQuery query,
        IPlatformTenantMetricsReader reader,
        TimeProvider clock,
        CancellationToken ct
    )
    {
        if (query.Months is < 1 or > MaxMonths)
            return Result.Failure<PlatformTenantMetricsResponse>(
                new Error("Tenant.MetricsWindow", $"Months must be between 1 and {MaxMonths}.")
            );

        var nowUtc = clock.GetUtcNow().UtcDateTime;
        var from = new DateTime(nowUtc.Year, nowUtc.Month, 1, 0, 0, 0, DateTimeKind.Utc).AddMonths(1 - query.Months);
        var byStatus = await reader.CountByStatusAsync(ct);
        var byMonth = await reader.CountSignupsByMonthAsync(from, ct);

        // Los meses sin altas salen en cero para que la serie no tenga huecos.
        var months = Enumerable
            .Range(0, query.Months)
            .Select(offset => from.AddMonths(offset).ToString("yyyy-MM", CultureInfo.InvariantCulture))
            .Select(month => new TenantMonthSignupsResponse(month, byMonth.GetValueOrDefault(month)))
            .ToList();

        return Result.Success(
            new PlatformTenantMetricsResponse(
                nowUtc,
                byStatus.Values.Sum(),
                byStatus
                    .OrderBy(pair => pair.Key, StringComparer.Ordinal)
                    .Select(pair => new TenantStatusCountResponse(pair.Key, pair.Value))
                    .ToList(),
                months
            )
        );
    }
}
