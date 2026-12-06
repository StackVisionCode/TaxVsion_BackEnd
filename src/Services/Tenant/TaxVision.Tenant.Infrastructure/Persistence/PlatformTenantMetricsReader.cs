using System.Globalization;
using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using TaxVision.Tenant.Application.Tenants.Platform;

namespace TaxVision.Tenant.Infrastructure.Persistence;

/// <summary>V2-F6-L08: conteos de oficinas de clientes para las métricas comerciales de la consola.</summary>
public sealed class PlatformTenantMetricsReader(TenantDbContext db) : IPlatformTenantMetricsReader
{
    public async Task<IReadOnlyDictionary<string, int>> CountByStatusAsync(CancellationToken ct = default)
    {
        var rows = await db
            .Tenants.AsNoTracking()
            .Where(t => t.Kind == TenantKind.Customer)
            .GroupBy(t => t.Status)
            .Select(g => new { Status = g.Key, Count = g.Count() })
            .ToListAsync(ct);
        return rows.ToDictionary(r => r.Status.ToString(), r => r.Count, StringComparer.Ordinal);
    }

    public async Task<IReadOnlyDictionary<string, int>> CountSignupsByMonthAsync(
        DateTime fromUtc,
        CancellationToken ct = default
    )
    {
        var rows = await db
            .Tenants.AsNoTracking()
            .Where(t => t.Kind == TenantKind.Customer && t.CreatedAtUtc >= fromUtc)
            .GroupBy(t => new { t.CreatedAtUtc.Year, t.CreatedAtUtc.Month })
            .Select(g => new
            {
                g.Key.Year,
                g.Key.Month,
                Count = g.Count(),
            })
            .ToListAsync(ct);
        return rows.ToDictionary(
            r => new DateTime(r.Year, r.Month, 1).ToString("yyyy-MM", CultureInfo.InvariantCulture),
            r => r.Count,
            StringComparer.Ordinal
        );
    }
}
