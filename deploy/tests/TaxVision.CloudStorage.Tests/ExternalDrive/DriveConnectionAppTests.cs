using System.Net;
using System.Web;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.CloudStorage.Application.Abstractions;
using TaxVision.CloudStorage.Domain.Providers;
using TaxVision.CloudStorage.Infrastructure.Storage;
using TaxVision.CloudStorage.Tests.Storage;

namespace TaxVision.CloudStorage.Tests.ExternalDrive;

/// <summary>Cada drive sigue con la app con la que se conectó, aunque la plataforma cambie de app.</summary>
public sealed class DriveConnectionAppTests
{
    private static readonly Guid Tenant = Guid.NewGuid();

    [Fact]
    public async Task The_code_is_exchanged_by_the_app_that_opened_the_consent_and_stays_with_the_drive()
    {
        await using var db = ExternalDriveTestKit.NewDb();
        var http = new ScriptedHttpHandler()
            .OnJson(
                request => request.RequestUri!.AbsolutePath.EndsWith("/token", StringComparison.Ordinal),
                """{"access_token":"access","refresh_token":"refresh","expires_in":3600}"""
            )
            .OnJson(
                request => request.RequestUri!.AbsolutePath.EndsWith("/get_current_account", StringComparison.Ordinal),
                """{"email":"office@firm.com"}"""
            );
        var user = Guid.NewGuid();
        await using (var before = ExternalDriveTestKit.Services(db, http, apps: new FakeDriveProviderApps("old")))
        {
            var url = await Service(before).StartAsync(Tenant, user, null, CancellationToken.None);
            Assert.Equal("old", HttpUtility.ParseQueryString(new Uri(url.Value).Query)["client_id"]);
        }

        // Entre el consentimiento y la vuelta, la plataforma cambió de app.
        var stateId = (await db.CloudProviderOAuthStates.IgnoreQueryFilters().SingleAsync()).Id;
        await using var after = ExternalDriveTestKit.Services(db, http, apps: new FakeDriveProviderApps("old", "new"));
        Assert.True((await Service(after).CompleteAsync(stateId, "code", CancellationToken.None)).IsSuccess);

        var exchange = HttpUtility.ParseQueryString(http.Sent[0].Body);
        Assert.Equal("old", exchange["client_id"]);
        Assert.Equal("secret-of-old", exchange["client_secret"]);
        Assert.Equal("old", (await db.CloudConnections.IgnoreQueryFilters().SingleAsync()).ClientId);
        var entry = await db.CloudConnectionAuditEntries.IgnoreQueryFilters().SingleAsync();
        Assert.Equal(CloudConnectionStateReason.Connected, entry.Reason);
        Assert.Equal("o***@firm.com", entry.MaskedAccount);
    }

    [Fact]
    public async Task Revoking_uses_the_app_of_the_drive_and_never_another()
    {
        var http = new ScriptedHttpHandler()
            .OnJson(
                request => request.RequestUri!.AbsolutePath.EndsWith("/token", StringComparison.Ordinal),
                """{"access_token":"access"}"""
            )
            .On(_ => true, _ => new HttpResponseMessage(HttpStatusCode.OK));
        await using var services = ExternalDriveTestKit.Services(
            ExternalDriveTestKit.NewDb(),
            http,
            apps: new FakeDriveProviderApps("old", "new")
        );
        var revoker = ActivatorUtilities.CreateInstance<CloudProviderTokenRevoker>(
            services,
            NullLogger<CloudProviderTokenRevoker>.Instance
        );

        var outcome = await revoker.RevokeAsync(CloudProviderIds.Dropbox, "refresh", "old", CancellationToken.None);

        Assert.Equal(CloudProviderRevocationOutcome.Revoked, outcome);
        Assert.Contains("client_secret=secret-of-old", http.Sent[0].Body, StringComparison.Ordinal);

        http.Sent.Clear();
        outcome = await revoker.RevokeAsync(CloudProviderIds.Dropbox, "refresh", "gone", CancellationToken.None);
        Assert.Equal(CloudProviderRevocationOutcome.Failed, outcome);
        Assert.Empty(http.Sent);
    }

    private static DropboxConnectionService Service(IServiceProvider services) =>
        ActivatorUtilities.CreateInstance<DropboxConnectionService>(services);
}
