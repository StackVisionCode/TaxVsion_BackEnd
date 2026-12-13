using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using TaxVision.CloudStorage.Domain.Audit;
using TaxVision.CloudStorage.Infrastructure.Persistence;
using TaxVision.CloudStorage.Infrastructure.Persistence.Repositories;

namespace TaxVision.CloudStorage.Tests.Integration;

// F2-03 (CP-17, D-41): los accesos a archivos (con IP y navegador) se borran a los 12 meses.
public sealed class StorageAccessLogRetentionIntegrationTests : IAsyncLifetime
{
    private readonly Guid _office = Guid.NewGuid();
    private readonly DateTime _now = DateTime.UtcNow;

    public async Task InitializeAsync()
    {
        await using var db = NewContext();
        db.AccessLogs.Add(Log("old", _now.AddDays(-400)));
        db.AccessLogs.Add(Log("recent", _now.AddDays(-10)));
        await db.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        await using var db = NewContext();
        await db.AccessLogs.IgnoreQueryFilters().Where(l => l.TenantId == _office).ExecuteDeleteAsync();
    }

    [Fact]
    public async Task Access_logs_older_than_the_cutoff_are_purged()
    {
        await using (var db = NewContext())
        {
            var purged = await new StorageAuditRepository(db).PurgeOlderThanAsync(
                _now.AddMonths(-12),
                1000,
                CancellationToken.None
            );
            Assert.True(purged >= 1);
        }

        await using var check = NewContext();
        var left = await check
            .AccessLogs.IgnoreQueryFilters()
            .Where(l => l.TenantId == _office)
            .Select(l => l.Action)
            .ToListAsync();
        Assert.Equal(["recent"], left);
    }

    private StorageAccessLog Log(string action, DateTime at) =>
        StorageAccessLog.Create(_office, null, Guid.NewGuid(), action, "ok", "10.0.0.1", "test", "corr", null, at);

    private CloudStorageDbContext NewContext() =>
        new(
            new DbContextOptionsBuilder<CloudStorageDbContext>()
                .UseSqlServer(CloudStorageIntegrationDatabase.ConnectionString)
                .Options,
            new FixedTenant(_office)
        );

    private sealed class FixedTenant(Guid tenantId) : ITenantContext
    {
        public Guid TenantId => tenantId;
        public bool HasTenant => true;

        public void SetTenant(Guid id) { }
    }
}
