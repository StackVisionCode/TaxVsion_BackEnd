using TaxVision.Subscription.Domain.Metrics;
using TaxVision.Subscription.Infrastructure.Persistence.Repositories;

namespace TaxVision.Subscription.Tests.Integration;

/// <summary>V2-F6-L08 contra SQL Server: las lecturas de métricas cruzan oficinas y traen el precio base de la edición.</summary>
public sealed class CommercialMetricsReaderIntegrationTests : IAsyncLifetime
{
    private readonly SubscriptionIntegrationDb _db = new();

    public Task InitializeAsync() => Task.CompletedTask;

    public Task DisposeAsync() => _db.CleanupAsync();

    [Fact]
    public async Task Reads_the_office_with_its_base_price()
    {
        await _db.SeedActiveSubscriptionAsync(publishedPlan: true);
        await using var read = _db.NewContext();
        var reader = new CommercialMetricsReader(read);

        var rows = await reader.ListSubscriptionsAsync();
        var offices = await reader.ListMrrOfficesAsync(DateTime.UtcNow);

        Assert.Contains(rows, r => r.TenantId == _db.TenantId);
        var office = Assert.Single(offices, o => o.TenantId == _db.TenantId);
        Assert.True(office.BaseCents > 0);
        Assert.True(ContractedMrrCalculator.Counts(office));
    }
}
