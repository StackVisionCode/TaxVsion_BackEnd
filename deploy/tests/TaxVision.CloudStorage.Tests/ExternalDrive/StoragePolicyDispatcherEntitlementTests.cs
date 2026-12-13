using BuildingBlocks.Messaging.CloudStorageIntegrationEvents;
using BuildingBlocks.RateLimiting;
using TaxVision.CloudStorage.Domain.Providers;
using TaxVision.CloudStorage.Infrastructure.Storage;
using TaxVision.CloudStorage.Tests.Storage;

namespace TaxVision.CloudStorage.Tests.ExternalDrive;

/// <summary>Sin External Drive no se copia nada a la nube externa, aunque la política lo pida.</summary>
public sealed class StoragePolicyDispatcherEntitlementTests
{
    private static readonly Guid Tenant = Guid.NewGuid();

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 0)]
    public async Task A_file_is_copied_only_while_the_office_has_the_feature(bool entitled, int copies)
    {
        await using var db = ExternalDriveTestKit.NewDb();
        var policy = TenantStoragePolicy.Create(Tenant, CloudProviderIds.GoogleDrive);
        policy.Configure(CloudProviderIds.GoogleDrive, "both", null, null, null);
        db.StoragePolicies.Add(policy);
        await db.SaveChangesAsync();
        if (!entitled)
            await ExternalDriveTestKit.DenyAsync(db, Tenant);
        var adapter = new CountingAdapter();

        await new StoragePolicyDispatcher(
            db,
            [adapter],
            new AllModules(),
            ExternalDriveTestKit.Entitlement(db)
        ).CopyAvailableFileAsync(File(), CancellationToken.None);

        Assert.Equal(copies, adapter.Copied);
    }

    [Fact]
    public async Task A_backup_without_the_feature_does_not_run()
    {
        await using var db = ExternalDriveTestKit.NewDb();
        var policy = TenantStoragePolicy.Create(Tenant, CloudProviderIds.GoogleDrive);
        policy.Configure(CloudProviderIds.GoogleDrive, "backup", "daily", "00:00", "America/New_York");
        db.StoragePolicies.Add(policy);
        await db.SaveChangesAsync();
        await ExternalDriveTestKit.DenyAsync(db, Tenant);
        var adapter = new CountingAdapter();

        var ran = await new StoragePolicyDispatcher(
            db,
            [adapter],
            new AllModules(),
            ExternalDriveTestKit.Entitlement(db)
        ).BackupTenantAsync(Tenant, CancellationToken.None);

        Assert.False(ran);
        Assert.Equal(0, adapter.Backups);
    }

    private static FileAvailableIntegrationEvent File() =>
        new()
        {
            TenantId = Tenant,
            FileId = Guid.NewGuid(),
            ObjectKey = "tenants/t/documents/return.pdf",
            ContentType = "application/pdf",
            SizeBytes = 10,
            ChecksumSha256 = new string('a', 64),
            CreatedBy = Guid.NewGuid(),
            FolderType = "Documents",
            OriginalName = "return.pdf",
        };

    private sealed class CountingAdapter : IStoragePolicyProviderAdapter
    {
        public string ProviderId => CloudProviderIds.GoogleDrive;
        public int Copied { get; private set; }
        public int Backups { get; private set; }

        public Task CopyAvailableFileAsync(FileAvailableIntegrationEvent message, CancellationToken ct)
        {
            Copied++;
            return Task.CompletedTask;
        }

        public Task BackupTenantAsync(Guid tenantId, CancellationToken ct)
        {
            Backups++;
            return Task.CompletedTask;
        }

        public Task DeleteCopyAsync(
            TaxVision.CloudStorage.Domain.Providers.TenantCloudFileCopy copy,
            CancellationToken ct
        ) => Task.CompletedTask;
    }

    private sealed class AllModules : ITenantEntitlementModulesReader
    {
        public Task<IReadOnlyList<string>?> GetEnabledModulesAsync(Guid tenantId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<string>?>(null);
    }
}
