using TaxVision.Subscription.Application.Usage;
using TaxVision.Subscription.Domain.Usage;

namespace TaxVision.Subscription.Tests.TestDoubles;

public sealed class FakeTenantUsageSummaryRepository(params TenantUsageSummary[] seed) : ITenantUsageSummaryRepository
{
    private readonly List<TenantUsageSummary> _rows = [.. seed];

    public IReadOnlyList<TenantUsageSummary> Rows => _rows;

    public Task<TenantUsageSummary?> GetAsync(
        Guid tenantId,
        string key,
        string periodKey,
        CancellationToken ct = default
    ) => Task.FromResult(_rows.FirstOrDefault(r => r.TenantId == tenantId && r.Key == key && r.PeriodKey == periodKey));

    public Task<IReadOnlyList<TenantUsageSummary>> GetLatestPerKeyAsync(
        Guid tenantId,
        CancellationToken ct = default
    ) =>
        Task.FromResult<IReadOnlyList<TenantUsageSummary>>(
            _rows
                .Where(r => r.TenantId == tenantId)
                .GroupBy(r => r.Key)
                .Select(g => g.OrderByDescending(r => r.PeriodStartUtc).First())
                .ToArray()
        );

    public Task AddAsync(TenantUsageSummary summary, CancellationToken ct = default)
    {
        _rows.Add(summary);
        return Task.CompletedTask;
    }
}
