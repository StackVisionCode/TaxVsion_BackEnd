using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TaxVision.CloudStorage.Application.Configuration;
using TaxVision.CloudStorage.Domain.Providers;
using TaxVision.CloudStorage.Infrastructure.Storage;
using TaxVision.CloudStorage.Tests.ExternalDrive;
using Xunit;

namespace TaxVision.CloudStorage.Tests.Storage;

/// <summary>
/// CN-08 (D-17): cuando un archivo se borra para siempre en TaxOffix, su copia en Drive, OneDrive o Dropbox también
/// se borra. Si la oficina lo apaga, la copia queda. Si el proveedor falla, se reintenta y queda registrado.
/// </summary>
public sealed class CloudCopyDeletionSweepTests
{
    [Fact]
    public async Task A_purged_file_has_its_drive_copy_deleted()
    {
        var host = new CloudMirrorTestHost(GoogleDriveConnectionService.ProviderId);
        host.Http.OnJson(r => r.RequestUri!.Host == "oauth2.googleapis.com", """{"access_token":"at"}""")
            .On(r => r.Method == HttpMethod.Delete, _ => new HttpResponseMessage(HttpStatusCode.NoContent));
        await OrphanCopyAsync(host, GoogleDriveConnectionService.ProviderId, "drive-file-1", null);

        var deleted = await Sweep(host).RunOnceAsync(DateTime.UtcNow, CancellationToken.None);

        Assert.Equal(1, deleted);
        Assert.Equal(
            "https://www.googleapis.com/drive/v3/files/drive-file-1",
            host.Http.Sent.Single(x => x.Method == HttpMethod.Delete).Uri
        );
        Assert.Empty(await host.Db.CloudFileCopies.IgnoreQueryFilters().ToListAsync());
    }

    [Fact]
    public async Task A_purged_file_has_its_onedrive_and_dropbox_copies_deleted()
    {
        var oneDrive = new CloudMirrorTestHost(OneDriveConnectionService.ProviderId);
        oneDrive
            .Http.OnJson(r => r.RequestUri!.Host == "login.microsoftonline.com", """{"access_token":"at"}""")
            .On(r => r.Method == HttpMethod.Delete, _ => new HttpResponseMessage(HttpStatusCode.NotFound));
        await OrphanCopyAsync(oneDrive, OneDriveConnectionService.ProviderId, "item-1", null);

        var dropbox = new CloudMirrorTestHost(DropboxConnectionService.ProviderId);
        dropbox
            .Http.OnJson(r => r.RequestUri!.Host == "api.dropbox.com", """{"access_token":"at"}""")
            .OnJson(r => r.RequestUri!.AbsolutePath == "/2/files/delete_v2", "{}");
        await OrphanCopyAsync(dropbox, DropboxConnectionService.ProviderId, "id:abc", "/TaxOffix/w2.pdf");

        // Ya borrada en OneDrive (404) cuenta como hecha.
        Assert.Equal(1, await Sweep(oneDrive).RunOnceAsync(DateTime.UtcNow, CancellationToken.None));
        Assert.Equal(1, await Sweep(dropbox).RunOnceAsync(DateTime.UtcNow, CancellationToken.None));

        Assert.Equal(
            "https://graph.microsoft.com/v1.0/me/drive/items/item-1",
            oneDrive.Http.Sent.Single(x => x.Method == HttpMethod.Delete).Uri
        );
        Assert.Contains("\"path\":\"id:abc\"", dropbox.Http.Sent.Single(x => x.Uri.EndsWith("/delete_v2")).Body);
        Assert.Empty(await dropbox.Db.CloudFileCopies.IgnoreQueryFilters().ToListAsync());
    }

    [Fact]
    public async Task The_copy_is_kept_when_the_office_turned_the_option_off()
    {
        var host = new CloudMirrorTestHost(GoogleDriveConnectionService.ProviderId);
        var policy = TenantStoragePolicy.Create(host.TenantId, GoogleDriveConnectionService.ProviderId);
        policy.SetDeleteCloudCopies(false);
        host.Db.StoragePolicies.Add(policy);
        await OrphanCopyAsync(host, GoogleDriveConnectionService.ProviderId, "drive-file-1", null);

        await Sweep(host).RunOnceAsync(DateTime.UtcNow, CancellationToken.None);

        Assert.Empty(host.Http.Sent);
        Assert.Empty(await host.Db.CloudFileCopies.IgnoreQueryFilters().ToListAsync());
    }

    [Fact]
    public async Task A_provider_failure_is_recorded_and_retried_without_losing_the_copy()
    {
        var host = new CloudMirrorTestHost(GoogleDriveConnectionService.ProviderId);
        host.Http.OnJson(r => r.RequestUri!.Host == "oauth2.googleapis.com", """{"access_token":"at"}""")
            .OnJson(r => r.Method == HttpMethod.Delete, """{"error":"busy"}""", HttpStatusCode.ServiceUnavailable);
        await OrphanCopyAsync(host, GoogleDriveConnectionService.ProviderId, "drive-file-1", null);

        var deleted = await Sweep(host).RunOnceAsync(DateTime.UtcNow, CancellationToken.None);

        Assert.Equal(0, deleted);
        var copy = Assert.Single(await host.Db.CloudFileCopies.IgnoreQueryFilters().ToListAsync());
        Assert.Equal(1, copy.DeleteAttempts);
        Assert.NotNull(copy.LastDeleteAttemptAtUtc);
        Assert.Contains("503", copy.LastDeleteError);
    }

    // Copia cuyo archivo ya no existe en TaxOffix (se vació la papelera).
    private static async Task OrphanCopyAsync(
        CloudMirrorTestHost host,
        string provider,
        string remoteId,
        string? remotePath
    )
    {
        host.Db.CloudFileCopies.Add(
            TenantCloudFileCopy.Create(host.TenantId, Guid.NewGuid(), provider, remoteId, "sum", remotePath)
        );
        await host.Db.SaveChangesAsync();
    }

    private static CloudCopyDeletionSweep Sweep(CloudMirrorTestHost host)
    {
        var storage = Options.Create(new CloudStorageOptions { MainBucket = "main" });
        IStoragePolicyProviderAdapter[] adapters =
        [
            new GoogleDriveFileMirror(
                host.Db,
                host.Storage,
                host.Services,
                host.Clients,
                storage,
                new FakeDriveProviderApps(),
                host.Platform,
                NullLogger<GoogleDriveFileMirror>.Instance
            ),
            new OneDriveFileMirror(
                host.Db,
                host.Storage,
                host.Services,
                host.Clients,
                storage,
                new FakeDriveProviderApps(),
                host.Platform,
                NullLogger<OneDriveFileMirror>.Instance
            ),
            new DropboxFileMirror(
                host.Db,
                host.Storage,
                host.Services,
                host.Clients,
                storage,
                new FakeDriveProviderApps(),
                host.Platform,
                NullLogger<DropboxFileMirror>.Instance
            ),
        ];
        return new CloudCopyDeletionSweep(host.Db, adapters, NullLogger<CloudCopyDeletionSweep>.Instance);
    }
}
