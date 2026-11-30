using Microsoft.EntityFrameworkCore;
using TaxVision.Subscription.Application.Usage;
using TaxVision.Subscription.Domain.Usage;

namespace TaxVision.Subscription.Infrastructure.Persistence.Repositories;

// El consumidor corre sin oficina ambiente: IgnoreQueryFilters con la oficina explícita del evento o del token.
public sealed class TenantUsageSummaryRepository(SubscriptionDbContext db) : ITenantUsageSummaryRepository
{
    public Task<TenantUsageSummary?> GetAsync(
        Guid tenantId,
        string key,
        string periodKey,
        CancellationToken ct = default
    ) =>
        db
            .UsageSummaries.IgnoreQueryFilters()
            .FirstOrDefaultAsync(s => s.TenantId == tenantId && s.Key == key && s.PeriodKey == periodKey, ct);

    public async Task<IReadOnlyList<TenantUsageSummary>> GetLatestPerKeyAsync(
        Guid tenantId,
        CancellationToken ct = default
    )
    {
        // Pocas filas por oficina (una por clave y período): se elige la más reciente en memoria.
        var rows = await db
            .UsageSummaries.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(s => s.TenantId == tenantId)
            .ToListAsync(ct);
        return rows.GroupBy(s => s.Key, StringComparer.Ordinal)
            .Select(g => g.OrderByDescending(s => s.PeriodStartUtc).First())
            .ToArray();
    }

    public async Task AddAsync(TenantUsageSummary summary, CancellationToken ct = default) =>
        await db.UsageSummaries.AddAsync(summary, ct);
}
