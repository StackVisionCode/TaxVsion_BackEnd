using System.Net;
using BuildingBlocks.Messaging.CloudStorageIntegrationEvents;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TaxVision.CloudStorage.Application.Configuration;
using TaxVision.CloudStorage.Application.Providers;
using TaxVision.CloudStorage.Domain.Providers;
using TaxVision.CloudStorage.Infrastructure.Storage;
using TaxVision.CloudStorage.Tests.Storage;

namespace TaxVision.CloudStorage.Tests.ExternalDrive;

/// <summary>
/// El proveedor rechaza el token (invalid_grant al refrescar): la conexión pasa a Revoked con motivo
/// ProviderRejected, se borra el token y queda pendiente el aviso a los administradores; nada se sube. Una conexión Suspended
/// no se usa: ni refresca ni copia.
/// </summary>
public sealed class ProviderRejectedTokenTests
{
    [Theory]
    [InlineData(CloudProviderIds.GoogleDrive, "oauth2.googleapis.com")]
    [InlineData(CloudProviderIds.OneDrive, "login.microsoftonline.com")]
    [InlineData(CloudProviderIds.Dropbox, "api.dropbox.com")]
    public async Task A_rejected_refresh_token_revokes_the_connection_and_leaves_the_admin_notice_pending(
        string provider,
        string host
    )
    {
        var mirrorHost = new CloudMirrorTestHost(provider);
        var file = await mirrorHost.AddFileAsync();
        mirrorHost.Http.OnJson(
            r => r.RequestUri!.Host == host,
            """{"error":"invalid_grant","error_description":"The token was revoked."}""",
            HttpStatusCode.BadRequest
        );
        await using var services = ExternalDriveTestKit.Services(mirrorHost.Db, mirrorHost.Http);

        await Mirror(provider, mirrorHost, services)
            .CopyAvailableFileAsync(Available(mirrorHost, file), CancellationToken.None);

        var connection = await mirrorHost.Db.CloudConnections.IgnoreQueryFilters().SingleAsync();
        Assert.Equal(CloudConnectionState.Revoked, connection.State);
        Assert.Equal(CloudConnectionStateReason.ProviderRejected, connection.StateReason);
        Assert.Equal(string.Empty, connection.ProtectedRefreshToken);
        // El aviso queda pendiente: lo publica el barrido del worker con outbox.
        Assert.True(connection.AdminNoticePending);
        Assert.Single(mirrorHost.Http.Sent);
        Assert.Empty(await mirrorHost.Db.CloudFileCopies.IgnoreQueryFilters().ToListAsync());
        Assert.Single(await mirrorHost.Db.CloudConnectionAuditEntries.IgnoreQueryFilters().ToListAsync());
    }

    [Fact]
    public async Task A_misconfigured_client_is_not_taken_as_a_rejected_token()
    {
        var mirrorHost = new CloudMirrorTestHost(CloudProviderIds.GoogleDrive);
        var file = await mirrorHost.AddFileAsync();
        mirrorHost.Http.OnJson(
            r => r.RequestUri!.Host == "oauth2.googleapis.com",
            """{"error":"invalid_client"}""",
            HttpStatusCode.Unauthorized
        );
        await using var services = ExternalDriveTestKit.Services(mirrorHost.Db, mirrorHost.Http);

        await Assert.ThrowsAnyAsync<Exception>(() =>
            Mirror(CloudProviderIds.GoogleDrive, mirrorHost, services)
                .CopyAvailableFileAsync(Available(mirrorHost, file), CancellationToken.None)
        );

        var connection = await mirrorHost.Db.CloudConnections.IgnoreQueryFilters().SingleAsync();
        Assert.Equal(CloudConnectionState.Active, connection.State);
    }

    [Theory]
    [InlineData(CloudProviderIds.GoogleDrive)]
    [InlineData(CloudProviderIds.OneDrive)]
    [InlineData(CloudProviderIds.Dropbox)]
    public async Task A_suspended_connection_neither_refreshes_nor_copies(string provider)
    {
        var mirrorHost = new CloudMirrorTestHost(provider);
        var file = await mirrorHost.AddFileAsync();
        var connection = await mirrorHost.Db.CloudConnections.IgnoreQueryFilters().SingleAsync();
        connection.Suspend(CloudConnectionStateReason.EntitlementLost, "system", DateTime.UtcNow);
        await mirrorHost.Db.SaveChangesAsync();
        await using var services = ExternalDriveTestKit.Services(mirrorHost.Db, mirrorHost.Http);

        await Mirror(provider, mirrorHost, services)
            .CopyAvailableFileAsync(Available(mirrorHost, file), CancellationToken.None);

        Assert.Empty(mirrorHost.Http.Sent);
        Assert.Equal("refresh", connection.ProtectedRefreshToken);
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
                Options.Create(new GoogleDriveOptions { ClientId = "id", ClientSecret = "secret" }),
                host.Platform,
                NullLogger<GoogleDriveFileMirror>.Instance
            ),
            CloudProviderIds.OneDrive => new OneDriveFileMirror(
                host.Db,
                host.Storage,
                services,
                host.Clients,
                Options.Create(new CloudStorageOptions { MainBucket = "main" }),
                Options.Create(new OneDriveOptions { ClientId = "id", ClientSecret = "secret" }),
                host.Platform,
                NullLogger<OneDriveFileMirror>.Instance
            ),
            _ => new DropboxFileMirror(
                host.Db,
                host.Storage,
                services,
                host.Clients,
                Options.Create(new CloudStorageOptions { MainBucket = "main" }),
                Options.Create(new DropboxOptions { ClientId = "id", ClientSecret = "secret" }),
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
