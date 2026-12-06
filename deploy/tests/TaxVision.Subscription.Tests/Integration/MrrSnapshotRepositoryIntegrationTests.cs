using Microsoft.EntityFrameworkCore;
using TaxVision.Subscription.Domain.Metrics;
using TaxVision.Subscription.Infrastructure.Persistence.Repositories;

namespace TaxVision.Subscription.Tests.Integration;

/// <summary>V2-F6-L09 contra SQL Server: la foto se guarda con sus oficinas y el índice impide otra del mismo mes y moneda.</summary>
public sealed class MrrSnapshotRepositoryIntegrationTests : IAsyncLifetime
{
    // Mes lejano para no chocar con otras pruebas de la base temporal.
    private static readonly DateTime Month = new(2001, 3, 1, 0, 0, 0, DateTimeKind.Utc);

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await using var db = SubscriptionIntegrationDb.NewContext(Guid.Empty);
        await db.MrrMonthlySnapshots.Where(s => s.MonthStartUtc == Month).ExecuteDeleteAsync();
    }

    [Fact]
    public async Task Saves_the_month_once_with_its_offices()
    {
        var tenantId = Guid.NewGuid();
        await using (var write = SubscriptionIntegrationDb.NewContext(Guid.Empty))
        {
            var repository = new MrrSnapshotRepository(write);
            await repository.AddAsync(Take(tenantId));
            await write.SaveChangesAsync();
        }

        await using (var read = SubscriptionIntegrationDb.NewContext(Guid.Empty))
        {
            var repository = new MrrSnapshotRepository(read);
            Assert.True(await repository.ExistsAsync(Month));
            var saved = Assert.Single(await repository.GetMonthAsync(Month));
            Assert.Equal(12_500L, Assert.Single(saved.Offices, o => o.TenantId == tenantId).MrrCents);
        }

        await using var again = SubscriptionIntegrationDb.NewContext(Guid.Empty);
        await new MrrSnapshotRepository(again).AddAsync(Take(tenantId));
        await Assert.ThrowsAsync<BuildingBlocks.Results.ConflictException>(() => again.SaveChangesAsync());
    }

    private static MrrMonthlySnapshot Take(Guid tenantId) =>
        MrrMonthlySnapshot
            .Take(Month, "USD", new Dictionary<Guid, long> { [tenantId] = 12_500 }, null, DateTime.UtcNow)
            .Value;
}
