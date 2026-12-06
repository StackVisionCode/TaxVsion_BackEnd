using Microsoft.EntityFrameworkCore;
using TaxVision.CloudStorage.Application.Administration;
using TaxVision.CloudStorage.Domain.Providers;
using TaxVision.CloudStorage.Infrastructure.Persistence;
using TaxVision.CloudStorage.Infrastructure.Persistence.Repositories;
using TaxVision.CloudStorage.Tests.Application;

namespace TaxVision.CloudStorage.Tests.ExternalDrive;

/// <summary>
/// Un modo de copia (distinto de <c>crm</c>) exige External Drive, un proveedor conocido y una conexión Active de
/// ese proveedor. <c>crm</c> se guarda siempre.
/// </summary>
public sealed class StoragePolicyCommandEntitlementTests
{
    private static readonly Guid Tenant = Guid.NewGuid();

    [Fact]
    public async Task Crm_mode_is_saved_without_the_feature_or_a_connection()
    {
        await using var db = ExternalDriveTestKit.NewDb();
        await ExternalDriveTestKit.DenyAsync(db, Tenant);

        var result = await Run(db, "crm", CloudProviderIds.GoogleDrive);

        Assert.True(result.IsSuccess);
    }

    [Fact]
    public async Task A_copy_mode_without_the_feature_is_refused()
    {
        await using var db = ExternalDriveTestKit.NewDb();
        await ExternalDriveTestKit.ConnectAsync(db, Tenant);
        await ExternalDriveTestKit.DenyAsync(db, Tenant);

        var result = await Run(db, "both", CloudProviderIds.GoogleDrive);

        Assert.Equal("Entitlement.FeatureUnavailable", result.Error.Code);
        Assert.Empty(await db.StoragePolicies.IgnoreQueryFilters().ToListAsync());
    }

    [Fact]
    public async Task A_copy_mode_for_an_unknown_provider_is_refused()
    {
        await using var db = ExternalDriveTestKit.NewDb();

        var result = await Run(db, "primary", "box");

        Assert.Equal("StoragePolicy.UnknownProvider", result.Error.Code);
    }

    [Fact]
    public async Task A_copy_mode_without_an_active_connection_is_refused()
    {
        await using var db = ExternalDriveTestKit.NewDb();
        var other = await ExternalDriveTestKit.ConnectAsync(db, Tenant, CloudProviderIds.Dropbox);
        var suspended = await ExternalDriveTestKit.ConnectAsync(db, Tenant, CloudProviderIds.OneDrive);
        suspended.Suspend(CloudConnectionStateReason.EntitlementLost, "system", DateTime.UtcNow);
        await db.SaveChangesAsync();

        Assert.Equal(
            "StoragePolicy.ConnectionRequired",
            (await Run(db, "both", CloudProviderIds.GoogleDrive)).Error.Code
        );
        Assert.Equal("StoragePolicy.ConnectionRequired", (await Run(db, "both", CloudProviderIds.OneDrive)).Error.Code);
        Assert.NotNull(other);
    }

    [Fact]
    public async Task A_copy_mode_with_the_feature_and_an_active_connection_is_saved()
    {
        await using var db = ExternalDriveTestKit.NewDb();
        await ExternalDriveTestKit.ConnectAsync(db, Tenant);

        var result = await Run(db, "primary", CloudProviderIds.GoogleDrive);

        Assert.True(result.IsSuccess);
        Assert.Equal("primary", (await db.StoragePolicies.IgnoreQueryFilters().SingleAsync()).Mode);
    }

    private static async Task<BuildingBlocks.Results.Result> Run(CloudStorageDbContext db, string mode, string provider)
    {
        var result = await SetStorageProviderHandler.Handle(
            new SetStorageProviderCommand(Tenant, mode, provider, null, null, null),
            new StoragePolicyRepository(db),
            new TenantCloudConnectionRepository(db),
            ExternalDriveTestKit.Entitlement(db),
            new FakeUnitOfWork(),
            new FakeMessageBus(),
            CancellationToken.None
        );
        await db.SaveChangesAsync();
        return result;
    }
}
