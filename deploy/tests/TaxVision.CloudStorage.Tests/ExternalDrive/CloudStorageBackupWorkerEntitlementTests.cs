using System.Reflection;
using BuildingBlocks.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.CloudStorage.Application.Abstractions;
using TaxVision.CloudStorage.Application.Providers;
using TaxVision.CloudStorage.Domain.Providers;
using TaxVision.CloudStorage.Infrastructure.Persistence;
using TaxVision.CloudStorage.Infrastructure.Persistence.Repositories;
using TaxVision.CloudStorage.Infrastructure.Storage;

namespace TaxVision.CloudStorage.Tests.ExternalDrive;

/// <summary>Sin External Drive el respaldo programado no toma el candado ni queda marcado como hecho.</summary>
public sealed class CloudStorageBackupWorkerEntitlementTests
{
    [Fact]
    public async Task An_office_without_the_feature_is_skipped_and_its_backup_stays_pending()
    {
        var tenant = Guid.NewGuid();
        var db = ExternalDriveTestKit.NewDb();
        var policy = TenantStoragePolicy.Create(tenant, CloudProviderIds.GoogleDrive);
        policy.Configure(CloudProviderIds.GoogleDrive, "backup", "daily", "00:00", "America/New_York");
        db.StoragePolicies.Add(policy);
        await db.SaveChangesAsync();
        await ExternalDriveTestKit.DenyAsync(db, tenant);
        var lockRequests = 0;
        await using var services = new ServiceCollection()
            .AddSingleton(db)
            .AddScoped(sp =>
            {
                lockRequests++;
                return new SqlTenantBackupLock(sp.GetRequiredService<CloudStorageDbContext>());
            })
            .AddSingleton<ITenantEntitlementModulesReader>(new AllModules())
            .AddSingleton<ITenantCloudConnectionRepository, TenantCloudConnectionRepository>()
            .AddSingleton<ExternalDriveEntitlement>()
            .BuildServiceProvider();
        var worker = new CloudStorageBackupWorker(
            services.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<CloudStorageBackupWorker>.Instance
        );

        await (Task)
            typeof(CloudStorageBackupWorker)
                .GetMethod("RunDueBackupsAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(worker, [CancellationToken.None])!;

        Assert.Equal(0, lockRequests);
        Assert.Null((await db.StoragePolicies.IgnoreQueryFilters().SingleAsync()).LastBackupAtUtc);
    }

    private sealed class AllModules : ITenantEntitlementModulesReader
    {
        public Task<IReadOnlyList<string>?> GetEnabledModulesAsync(Guid tenantId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<string>?>(null);
    }
}
