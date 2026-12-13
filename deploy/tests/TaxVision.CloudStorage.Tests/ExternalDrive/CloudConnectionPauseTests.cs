using System.Net;
using BuildingBlocks.Messaging.CloudStorageIntegrationEvents;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TaxVision.CloudStorage.Application.Configuration;
using TaxVision.CloudStorage.Application.Providers;
using TaxVision.CloudStorage.Domain.Providers;
using TaxVision.CloudStorage.Infrastructure.Persistence.Repositories;
using TaxVision.CloudStorage.Infrastructure.Storage;
using TaxVision.CloudStorage.Tests.Storage;

namespace TaxVision.CloudStorage.Tests.ExternalDrive;

/// <summary>
/// D-93: una conexión en pausa no refresca ni copia; un administrador la reanuda. OneDrive pide solo su carpeta de
/// la app; las conexiones de antes siguen refrescando con su permiso y avisan una vez que hay que reconectar.
/// </summary>
public sealed class CloudConnectionPauseTests
{
    [Theory]
    [InlineData(CloudProviderIds.GoogleDrive)]
    [InlineData(CloudProviderIds.OneDrive)]
    [InlineData(CloudProviderIds.Dropbox)]
    public async Task A_paused_connection_neither_refreshes_nor_copies(string provider)
    {
        var host = new CloudMirrorTestHost(provider);
        var file = await host.AddFileAsync();
        var connection = await host.Db.CloudConnections.IgnoreQueryFilters().SingleAsync();
        connection.Pause(CloudConnectionReviewReasons.ConnectedByOffboardedUser, "system", DateTime.UtcNow);
        await host.Db.SaveChangesAsync();
        await using var services = ExternalDriveTestKit.Services(host.Db, host.Http);

        await Mirror(provider, host, services).CopyAvailableFileAsync(Available(host, file), CancellationToken.None);

        Assert.Empty(host.Http.Sent);
        Assert.Equal("refresh", connection.ProtectedRefreshToken);
    }

    [Theory]
    [InlineData(false, "Files.ReadWrite", "Files.ReadWrite.AppFolder")]
    [InlineData(true, "Files.ReadWrite.AppFolder", "Files.ReadWrite")]
    public async Task Onedrive_refreshes_with_the_permission_the_connection_was_granted(
        bool appFolderGrant,
        string expectedScope,
        string unexpectedScope
    )
    {
        var host = new CloudMirrorTestHost(CloudProviderIds.OneDrive);
        if (appFolderGrant)
        {
            // La del host todavía no está guardada: se cambia por una con el permiso nuevo.
            host.Db.CloudConnections.Remove(host.Db.CloudConnections.Local.Single());
            host.Db.CloudConnections.Add(
                TenantCloudConnection.Connect(
                    host.TenantId,
                    CloudProviderIds.OneDrive,
                    "owner@example.test",
                    "refresh",
                    Guid.NewGuid(),
                    CloudProviderScopes.OneDrive
                )
            );
            await host.Db.SaveChangesAsync();
        }
        var file = await host.AddFileAsync();
        host.Http.OnJson(
            r => r.RequestUri!.Host == "login.microsoftonline.com",
            """{"error":"invalid_grant"}""",
            HttpStatusCode.BadRequest
        );
        await using var services = ExternalDriveTestKit.Services(host.Db, host.Http);

        await Mirror(CloudProviderIds.OneDrive, host, services)
            .CopyAvailableFileAsync(Available(host, file), CancellationToken.None);

        var scope = Assert
            .Single(host.Http.Sent)
            .Body.Split('&')
            .Select(pair => pair.Split('=', 2))
            .Where(pair => pair[0] == "scope")
            .Select(pair => WebUtility.UrlDecode(pair[1]))
            .Single()
            .Split(' ');
        Assert.Contains(expectedScope, scope);
        Assert.DoesNotContain(unexpectedScope, scope);
    }

    [Fact]
    public async Task A_legacy_onedrive_connection_is_announced_once_as_reconnect_required()
    {
        await using var db = ExternalDriveTestKit.NewDb();
        var tenant = Guid.NewGuid();
        var connection = await ExternalDriveTestKit.ConnectAsync(db, tenant, CloudProviderIds.OneDrive);
        var repository = new TenantCloudConnectionRepository(db);
        var lifecycle = new CloudConnectionLifecycle(repository, new FakeTokenRevoker());

        Assert.Contains(tenant, await repository.ListTenantsDueForSweepAsync(DateTime.UtcNow, CancellationToken.None));
        var first = await lifecycle.SweepGraceAsync(tenant, DateTime.UtcNow, CancellationToken.None);
        await db.SaveChangesAsync();
        var second = await lifecycle.SweepGraceAsync(tenant, DateTime.UtcNow, CancellationToken.None);

        var notice = Assert.Single(first);
        Assert.Equal(CloudConnectionNoticeKind.ReconnectRequired, notice.Kind);
        var evt = Assert.IsType<CloudConnectionReviewRequiredIntegrationEvent>(notice.ToPublishedEvent("c-1"));
        Assert.Equal(CloudConnectionReviewReasons.BroaderPermissions, evt.Reason);
        Assert.Equal(connection.Id, evt.ConnectionId);
        Assert.Empty(second);
        Assert.True(connection.IsActive);
        Assert.DoesNotContain(
            tenant,
            await repository.ListTenantsDueForSweepAsync(DateTime.UtcNow, CancellationToken.None)
        );
    }

    [Fact]
    public async Task An_admin_resumes_a_paused_connection_with_audit()
    {
        await using var db = ExternalDriveTestKit.NewDb();
        var tenant = Guid.NewGuid();
        var connection = await ExternalDriveTestKit.ConnectAsync(db, tenant, CloudProviderIds.Dropbox);
        connection.Pause(CloudConnectionReviewReasons.ConnectedByOffboardedUser, "system", DateTime.UtcNow);
        await db.SaveChangesAsync();
        var admin = Guid.NewGuid();

        var resumed = await new CloudConnectionResumer(db).ResumeAsync(
            tenant,
            CloudProviderIds.Dropbox,
            admin,
            CancellationToken.None
        );

        Assert.True(resumed.IsSuccess);
        Assert.Equal(CloudConnectionState.Active, connection.State);
        var audit = await db.CloudConnectionAuditEntries.IgnoreQueryFilters().SingleAsync();
        Assert.Equal(CloudConnectionStateReason.ResumedByOffice, audit.Reason);
        Assert.Equal(admin.ToString(), audit.Actor);
    }

    private static IStoragePolicyProviderAdapter Mirror(
        string provider,
        CloudMirrorTestHost host,
        IServiceProvider services
    ) =>
        provider switch
        {
            CloudProviderIds.GoogleDrive => new GoogleDriveFileMirror(
                host.Db,
                host.Storage,
                services,
                host.Clients,
                Options.Create(new CloudStorageOptions { MainBucket = "main" }),
                new FakeDriveProviderApps(),
                host.Platform,
                NullLogger<GoogleDriveFileMirror>.Instance
            ),
            CloudProviderIds.OneDrive => new OneDriveFileMirror(
                host.Db,
                host.Storage,
                services,
                host.Clients,
                Options.Create(new CloudStorageOptions { MainBucket = "main" }),
                new FakeDriveProviderApps(),
                host.Platform,
                NullLogger<OneDriveFileMirror>.Instance
            ),
            _ => new DropboxFileMirror(
                host.Db,
                host.Storage,
                services,
                host.Clients,
                Options.Create(new CloudStorageOptions { MainBucket = "main" }),
                new FakeDriveProviderApps(),
                host.Platform,
                NullLogger<DropboxFileMirror>.Instance
            ),
        };

    private static FileAvailableIntegrationEvent Available(
        CloudMirrorTestHost host,
        TaxVision.CloudStorage.Domain.Files.FileObject file
    ) =>
        new()
        {
            TenantId = host.TenantId,
            FileId = file.Id,
            ObjectKey = file.ObjectKey,
            ContentType = "application/pdf",
            SizeBytes = file.SizeBytes,
            ChecksumSha256 = CloudMirrorTestHost.Checksum,
            CreatedBy = file.CreatedBy,
        };
}
