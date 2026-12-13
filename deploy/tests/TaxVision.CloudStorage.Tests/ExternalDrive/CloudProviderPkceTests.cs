using System.Net;
using System.Web;
using BuildingBlocks.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TaxVision.CloudStorage.Domain.Providers;
using TaxVision.CloudStorage.Infrastructure.Storage;
using TaxVision.CloudStorage.Tests.Storage;

namespace TaxVision.CloudStorage.Tests.ExternalDrive;

/// <summary>CN-10: los tres proveedores conectan con PKCE (S256); el verificador no sale en la URL.</summary>
public sealed class CloudProviderPkceTests
{
    [Theory]
    [InlineData(CloudProviderIds.GoogleDrive)]
    [InlineData(CloudProviderIds.OneDrive)]
    [InlineData(CloudProviderIds.Dropbox)]
    public async Task The_code_is_exchanged_with_the_verifier_of_the_challenge(string provider)
    {
        await using var db = ExternalDriveTestKit.NewDb();
        var http = new ScriptedHttpHandler().On(
            _ => true,
            _ => new HttpResponseMessage(HttpStatusCode.InternalServerError)
        );
        await using var services = ExternalDriveTestKit.Services(db, http);

        var url = new Uri((await Start(services, provider)).Value);
        var query = HttpUtility.ParseQueryString(url.Query);
        Assert.Equal("S256", query["code_challenge_method"]);

        var stateId = (await db.CloudProviderOAuthStates.IgnoreQueryFilters().SingleAsync()).Id;
        await Assert.ThrowsAsync<HttpRequestException>(() => Complete(services, provider, stateId));

        var verifier = HttpUtility.ParseQueryString(Assert.Single(http.Sent).Body)["code_verifier"];
        Assert.False(string.IsNullOrEmpty(verifier));
        Assert.Equal(Pkce.ChallengeFor(verifier), query["code_challenge"]);
        Assert.DoesNotContain(verifier, url.Query);
    }

    private static Task<BuildingBlocks.Results.Result<string>> Start(IServiceProvider services, string provider) =>
        provider switch
        {
            CloudProviderIds.GoogleDrive => ActivatorUtilities
                .CreateInstance<GoogleDriveConnectionService>(services)
                .StartAsync(Guid.NewGuid(), Guid.NewGuid(), null, CancellationToken.None),
            CloudProviderIds.OneDrive => ActivatorUtilities
                .CreateInstance<OneDriveConnectionService>(services)
                .StartAsync(Guid.NewGuid(), Guid.NewGuid(), null, CancellationToken.None),
            _ => ActivatorUtilities
                .CreateInstance<DropboxConnectionService>(services)
                .StartAsync(Guid.NewGuid(), Guid.NewGuid(), null, CancellationToken.None),
        };

    private static Task Complete(IServiceProvider services, string provider, Guid stateId) =>
        provider switch
        {
            CloudProviderIds.GoogleDrive => ActivatorUtilities
                .CreateInstance<GoogleDriveConnectionService>(services)
                .CompleteAsync(stateId, "code", CancellationToken.None),
            CloudProviderIds.OneDrive => ActivatorUtilities
                .CreateInstance<OneDriveConnectionService>(services)
                .CompleteAsync(stateId, "code", CancellationToken.None),
            _ => ActivatorUtilities
                .CreateInstance<DropboxConnectionService>(services)
                .CompleteAsync(stateId, "code", CancellationToken.None),
        };
}
