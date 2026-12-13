using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using BuildingBlocks.Security;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using TaxVision.CloudStorage.Application.Abstractions;
using TaxVision.CloudStorage.Application.Platform.Providers;
using TaxVision.CloudStorage.Domain.Providers;

namespace TaxVision.CloudStorage.Infrastructure.Storage;

/// <summary>
/// Revocación en el proveedor al desconectar, al vencer la gracia y al purgar la oficina. Google: endpoint de
/// revocación. Dropbox: se canjea el token por uno de acceso y se revoca (revoca también el de refresco). OneDrive:
/// Microsoft no revoca un token suelto; se cierran las sesiones del usuario con revokeSignInSessions, que exige el
/// permiso User.RevokeSessions.All (solo cuentas de trabajo). Sin ese permiso queda NotSupported y el token local se
/// borra igual. Nunca toca archivos.
/// </summary>
public sealed class CloudProviderTokenRevoker(
    IHttpClientFactory clients,
    IServiceProvider services,
    IDriveProviderApps apps,
    ILogger<CloudProviderTokenRevoker> logger
) : ICloudProviderTokenRevoker
{
    public async Task<CloudProviderRevocationOutcome> RevokeAsync(
        string provider,
        string protectedRefreshToken,
        string? clientId,
        CancellationToken ct
    )
    {
        if (
            string.IsNullOrEmpty(protectedRefreshToken)
            || !services
                .GetRequiredService<ISecretProtector>()
                .TryUnprotect(protectedRefreshToken, out var refreshToken, out _)
        )
            return CloudProviderRevocationOutcome.Failed;
        try
        {
            // Google revoca con el propio token: no necesita la app.
            if (provider == CloudProviderIds.GoogleDrive)
                return OutcomeOf(await RevokeGoogleAsync(refreshToken, ct));
            var app = await apps.FindAsync(provider, clientId, ct);
            if (app.IsFailure)
                return CloudProviderRevocationOutcome.Failed;
            return provider switch
            {
                CloudProviderIds.OneDrive => await RevokeOneDriveAsync(refreshToken, app.Value, ct),
                CloudProviderIds.Dropbox => OutcomeOf(await RevokeDropboxAsync(refreshToken, app.Value, ct)),
                _ => CloudProviderRevocationOutcome.Failed,
            };
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            logger.LogWarning(
                "Provider token revocation failed for {Provider}: {FailureType}",
                provider,
                ex.GetType().Name
            );
            return CloudProviderRevocationOutcome.Failed;
        }
    }

    private static CloudProviderRevocationOutcome OutcomeOf(bool revoked) =>
        revoked ? CloudProviderRevocationOutcome.Revoked : CloudProviderRevocationOutcome.Failed;

    private async Task<bool> RevokeGoogleAsync(string refreshToken, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://oauth2.googleapis.com/revoke")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["token"] = refreshToken }),
        };
        using var response = await clients.CreateClient("google-drive-oauth").SendAsync(request, ct);
        return response.IsSuccessStatusCode;
    }

    private async Task<bool> RevokeDropboxAsync(string refreshToken, DriveAppCredentials app, CancellationToken ct)
    {
        using var tokenResponse = await clients
            .CreateClient("dropbox-oauth")
            .PostAsync(
                "https://api.dropbox.com/oauth2/token",
                new FormUrlEncodedContent(
                    new Dictionary<string, string>
                    {
                        ["client_id"] = app.ClientId,
                        ["client_secret"] = app.ClientSecret,
                        ["refresh_token"] = refreshToken,
                        ["grant_type"] = "refresh_token",
                    }
                ),
                ct
            );
        if (!tokenResponse.IsSuccessStatusCode)
            return false;
        var token = await tokenResponse.Content.ReadFromJsonAsync<AccessTokenResponse>(cancellationToken: ct);
        if (string.IsNullOrWhiteSpace(token?.AccessToken))
            return false;
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://api.dropboxapi.com/2/auth/token/revoke");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.AccessToken);
        using var response = await clients.CreateClient("dropbox-api").SendAsync(request, ct);
        return response.IsSuccessStatusCode;
    }

    // CP-05: token para User.RevokeSessions.All con el mismo refresh; si Entra no lo concede (cuenta personal o
    // permiso sin consentir) no hay revocación posible en Microsoft.
    private async Task<CloudProviderRevocationOutcome> RevokeOneDriveAsync(
        string refreshToken,
        DriveAppCredentials app,
        CancellationToken ct
    )
    {
        using var tokenResponse = await clients
            .CreateClient("onedrive-oauth")
            .PostAsync(
                MicrosoftTokenEndpoint,
                new FormUrlEncodedContent(
                    new Dictionary<string, string>
                    {
                        ["client_id"] = app.ClientId,
                        ["client_secret"] = app.ClientSecret,
                        ["refresh_token"] = refreshToken,
                        ["grant_type"] = "refresh_token",
                        ["scope"] = RevokeSessionsScope,
                    }
                ),
                ct
            );
        if ((int)tokenResponse.StatusCode is 400 or 401)
        {
            logger.LogInformation(
                "OneDrive token could not be revoked: the account did not grant User.RevokeSessions.All."
            );
            return CloudProviderRevocationOutcome.NotSupported;
        }
        if (!tokenResponse.IsSuccessStatusCode)
            return CloudProviderRevocationOutcome.Failed;
        var token = await tokenResponse.Content.ReadFromJsonAsync<AccessTokenResponse>(cancellationToken: ct);
        if (string.IsNullOrWhiteSpace(token?.AccessToken))
            return CloudProviderRevocationOutcome.Failed;

        using var request = new HttpRequestMessage(HttpMethod.Post, MicrosoftRevokeSessionsEndpoint);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.AccessToken);
        using var response = await clients.CreateClient("onedrive-graph").SendAsync(request, ct);
        if (response.IsSuccessStatusCode)
            return CloudProviderRevocationOutcome.Revoked;
        return (int)response.StatusCode is 401 or 403
            ? CloudProviderRevocationOutcome.NotSupported
            : CloudProviderRevocationOutcome.Failed;
    }

    private const string MicrosoftTokenEndpoint = "https://login.microsoftonline.com/common/oauth2/v2.0/token";
    private const string MicrosoftRevokeSessionsEndpoint = "https://graph.microsoft.com/v1.0/me/revokeSignInSessions";
    private const string RevokeSessionsScope = "https://graph.microsoft.com/User.RevokeSessions.All";

    private sealed record AccessTokenResponse([property: JsonPropertyName("access_token")] string? AccessToken);
}
