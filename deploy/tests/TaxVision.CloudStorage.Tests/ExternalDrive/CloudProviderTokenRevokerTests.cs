using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.CloudStorage.Application.Abstractions;
using TaxVision.CloudStorage.Domain.Providers;
using TaxVision.CloudStorage.Infrastructure.Storage;
using TaxVision.CloudStorage.Tests.Storage;

namespace TaxVision.CloudStorage.Tests.ExternalDrive;

/// <summary>
/// CP-05: Microsoft no revoca un token suelto; la revocación de OneDrive pide un token para cerrar las sesiones del
/// usuario y llama a revokeSignInSessions. Sin ese permiso concedido no hace nada más y lo dice.
/// </summary>
public sealed class CloudProviderTokenRevokerTests
{
    private const string TokenEndpoint = "https://login.microsoftonline.com/common/oauth2/v2.0/token";
    private const string RevokeSessions = "https://graph.microsoft.com/v1.0/me/revokeSignInSessions";

    [Fact]
    public async Task OneDrive_revokes_the_sign_in_sessions_with_the_refresh_token()
    {
        var http = new ScriptedHttpHandler()
            .OnJson(r => r.RequestUri!.ToString() == TokenEndpoint, """{"access_token":"graph-access"}""")
            .OnJson(r => r.RequestUri!.ToString() == RevokeSessions, """{"value":true}""");

        var outcome = await Revoker(http)
            .RevokeAsync(CloudProviderIds.OneDrive, "refresh-token", null, CancellationToken.None);

        Assert.Equal(CloudProviderRevocationOutcome.Revoked, outcome);
        var token = Assert.Single(http.Sent, s => s.Uri == TokenEndpoint);
        Assert.Contains("grant_type=refresh_token", token.Body);
        Assert.Contains("refresh_token=refresh-token", token.Body);
        Assert.Contains("User.RevokeSessions.All", Uri.UnescapeDataString(token.Body));
        var revoke = Assert.Single(http.Sent, s => s.Uri == RevokeSessions);
        Assert.Equal(HttpMethod.Post, revoke.Method);
    }

    [Fact]
    public async Task OneDrive_without_the_permission_is_not_supported_and_calls_nothing_else()
    {
        var http = new ScriptedHttpHandler().OnJson(
            r => r.RequestUri!.ToString() == TokenEndpoint,
            """{"error":"invalid_grant","error_description":"AADSTS65001: consent required"}""",
            HttpStatusCode.BadRequest
        );

        var outcome = await Revoker(http)
            .RevokeAsync(CloudProviderIds.OneDrive, "refresh-token", null, CancellationToken.None);

        Assert.Equal(CloudProviderRevocationOutcome.NotSupported, outcome);
        Assert.Single(http.Sent);
        Assert.DoesNotContain(http.Sent, s => s.Uri == RevokeSessions);
    }

    private static CloudProviderTokenRevoker Revoker(ScriptedHttpHandler http)
    {
        var services = ExternalDriveTestKit.Services(ExternalDriveTestKit.NewDb(), http);
        return ActivatorUtilities.CreateInstance<CloudProviderTokenRevoker>(
            services,
            NullLogger<CloudProviderTokenRevoker>.Instance
        );
    }
}
