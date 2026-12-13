using TaxVision.CloudStorage.Application.Abstractions;
using TaxVision.CloudStorage.Application.Administration;
using TaxVision.CloudStorage.Domain.Providers;
using Xunit;

namespace TaxVision.CloudStorage.Tests.Application;

/// <summary>
/// P23 (backup a Drive): la zona del backup es IANA. Un id de Windows depende del sistema que corra el job, así que
/// se rechaza; uno IANA se guarda normalizado.
/// </summary>
public sealed class SetStorageProviderHandlerTests
{
    private static readonly Guid Tenant = Guid.NewGuid();

    [Fact]
    public async Task A_windows_time_zone_is_rejected()
    {
        var result = await Run("Eastern Standard Time", new Policies());

        Assert.Equal("StoragePolicy.InvalidTimeZone", result.Error.Code);
    }

    [Fact]
    public async Task An_iana_time_zone_is_stored_normalized()
    {
        var policies = new Policies();

        var result = await Run("  America/New_York ", policies);

        Assert.True(result.IsSuccess);
        Assert.Equal("America/New_York", policies.Saved?.BackupTimeZoneId);
    }

    [Fact]
    public async Task An_operator_changing_the_office_storage_mode_is_recorded_for_that_office()
    {
        var bus = new FakeMessageBus();

        await Run("America/New_York", new Policies(), bus, TestDoubles.OperatorStamps.Operator);
        await Run("America/Chicago", new Policies(), bus);

        var record = TestDoubles.OperatorStamps.SingleAudit(bus.Published);
        Assert.Equal(
            TaxVision.CloudStorage.Application.Platform.CloudStorageOperatorAudit.StorageProviderSet,
            record.Action
        );
        Assert.Equal(Tenant, record.TargetTenantId);
        Assert.Null(record.BeforeJson);
        Assert.Contains("\"mode\":\"backup\"", record.AfterJson);
        Assert.DoesNotContain("office@firm.com", record.AfterJson);
    }

    // CN-08: el administrador apaga y vuelve a encender el borrado de las copias en la nube; sin valor no cambia.
    [Fact]
    public async Task The_office_can_turn_off_deleting_cloud_copies_and_the_policy_reports_it()
    {
        var policies = new Policies();
        await Run("America/New_York", policies);
        Assert.True(policies.Saved!.DeleteCloudCopies);

        await Run("America/New_York", policies, deleteCloudCopies: false);
        Assert.False(policies.Saved.DeleteCloudCopies);

        await Run("America/New_York", policies);
        Assert.False(policies.Saved.DeleteCloudCopies);

        var read = await GetStoragePolicyHandler.Handle(
            new GetStoragePolicyQuery(Tenant),
            policies,
            Connections,
            new TaxVision.CloudStorage.Application.Providers.ExternalDriveEntitlement(Connections),
            CancellationToken.None
        );
        Assert.False(read.Value.DeleteCloudCopies);
    }

    // CN-11 (D-93): "Use cloud storage for new files" hacía lo mismo que "Use both"; quien lo mande guarda "both".
    [Fact]
    public async Task The_retired_cloud_for_new_files_option_is_saved_as_use_both()
    {
        var policies = new Policies();

        var result = await SetStorageProviderHandler.Handle(
            new SetStorageProviderCommand(Tenant, "primary", "google-drive", null, null, null),
            policies,
            Connections,
            new TaxVision.CloudStorage.Application.Providers.ExternalDriveEntitlement(Connections),
            new FakeUnitOfWork(),
            new FakeMessageBus(),
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        Assert.Equal("both", policies.Saved?.Mode);
    }

    private static Task<BuildingBlocks.Results.Result> Run(
        string zone,
        Policies policies,
        FakeMessageBus? bus = null,
        BuildingBlocks.Messaging.PlatformIntegrationEvents.PlatformOperatorStamp? stamp = null,
        bool? deleteCloudCopies = null
    ) =>
        SetStorageProviderHandler.Handle(
            new SetStorageProviderCommand(
                Tenant,
                "backup",
                "google-drive",
                "daily",
                "02:30",
                zone,
                stamp,
                deleteCloudCopies
            ),
            policies,
            Connections,
            new TaxVision.CloudStorage.Application.Providers.ExternalDriveEntitlement(Connections),
            new FakeUnitOfWork(),
            bus ?? new FakeMessageBus(),
            CancellationToken.None
        );

    // Un respaldo exige una conexión Active del proveedor (External Drive).
    private static readonly FakeTenantCloudConnectionRepository Connections = new(
        TenantCloudConnection.Connect(Tenant, "google-drive", "office@firm.com", "token")
    );

    private sealed class Policies : IStoragePolicyRepository
    {
        public TenantStoragePolicy? Saved { get; private set; }

        public void Add(TenantStoragePolicy policy) => Saved = policy;

        public Task<TenantStoragePolicy?> GetAsync(Guid tenantId, CancellationToken ct) => Task.FromResult(Saved);

        public Task<IReadOnlyList<string>> ListConnectedProviderIdsAsync(Guid tenantId, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<string>>([]);
    }
}
