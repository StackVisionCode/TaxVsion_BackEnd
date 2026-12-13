using BuildingBlocks.Infrastructure.Security;
using BuildingBlocks.Security;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TaxVision.CloudStorage.Application.Platform.Providers;
using TaxVision.CloudStorage.Domain.Providers;
using TaxVision.CloudStorage.Infrastructure.Storage;
using TaxVision.CloudStorage.Infrastructure.Storage.ProviderApps;

namespace TaxVision.CloudStorage.Tests.ExternalDrive;

/// <summary>Con qué app trabaja cada drive: la suya, la de la configuración o ninguna.</summary>
public sealed class DriveProviderAppsCacheTests
{
    private const string OldKey = "oldappkey123456";
    private const string NewKey = "newappkey123456";

    private readonly FakeDriveProviderAppRepository _repository = new();
    private readonly AesGcmSecretProtector _protector = new(new byte[32]);

    [Fact]
    public async Task Without_stored_apps_the_configuration_is_used()
    {
        var cache = NewCache(OldKey);
        await cache.ReloadAsync(CancellationToken.None);

        Assert.Equal(OldKey, cache.Current(CloudProviderIds.Dropbox).Value.ClientId);
        Assert.Equal("DriveProviderApp.NotConfigured", cache.Current(CloudProviderIds.OneDrive).Error.Code);
    }

    [Fact]
    public async Task New_drives_use_the_current_app_and_old_ones_keep_theirs()
    {
        Store(OldKey).Retire(null, DateTime.UtcNow);
        Store(NewKey);
        var cache = NewCache(configuredClientId: "");
        await cache.ReloadAsync(CancellationToken.None);

        Assert.Equal(NewKey, cache.Current(CloudProviderIds.Dropbox).Value.ClientId);
        Assert.Equal(OldKey, (await FindAsync(cache, OldKey)).Value.ClientId);
        // Conexión de antes de guardar la app: nunca la reemplazante.
        Assert.Equal(OldKey, (await FindAsync(cache, null)).Value.ClientId);
    }

    [Fact]
    public async Task An_app_saved_by_another_replica_is_found_by_reading_again()
    {
        var cache = NewCache(configuredClientId: "");
        Store(NewKey);

        Assert.True((await FindAsync(cache, NewKey)).IsSuccess);
    }

    [Fact]
    public async Task A_database_failure_keeps_the_last_good_read()
    {
        Store(NewKey);
        var cache = NewCache(configuredClientId: "");
        await cache.ReloadAsync(CancellationToken.None);
        _repository.Fails = true;

        Assert.False(await cache.ReloadAsync(CancellationToken.None));
        Assert.Equal(NewKey, cache.Current(CloudProviderIds.Dropbox).Value.ClientId);

        var missing = await FindAsync(NewCache(configuredClientId: ""), OldKey);
        Assert.Equal("DriveProviderApp.Unavailable", missing.Error.Code);
    }

    private static Task<BuildingBlocks.Results.Result<DriveAppCredentials>> FindAsync(
        DriveProviderAppsCache cache,
        string? clientId
    ) => cache.FindAsync(CloudProviderIds.Dropbox, clientId, CancellationToken.None);

    private DriveProviderApp Store(string clientId)
    {
        var app = DriveApps.New(CloudProviderIds.Dropbox, clientId, "stored-secret", _protector);
        _repository.Apps.Add(app);
        return app;
    }

    private DriveProviderAppsCache NewCache(string configuredClientId) =>
        new(
            new ServiceCollection()
                .AddSingleton<IDriveProviderAppRepository>(_repository)
                .AddSingleton<ISecretProtector>(_protector)
                .BuildServiceProvider()
                .GetRequiredService<IServiceScopeFactory>(),
            Options.Create(new GoogleDriveOptions()),
            Options.Create(new OneDriveOptions()),
            Options.Create(new DropboxOptions { ClientId = configuredClientId, ClientSecret = "env-secret" }),
            TimeProvider.System,
            NullLogger<DriveProviderAppsCache>.Instance
        );
}
