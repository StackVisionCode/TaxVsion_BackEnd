using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using BuildingBlocks.Security;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TaxVision.CloudStorage.Application.Abstractions;
using TaxVision.CloudStorage.Domain.Providers;

namespace TaxVision.CloudStorage.Infrastructure.Storage;

/// <summary>
/// Revocación en el proveedor al desconectar y al vencer la gracia. Google: endpoint de revocación. Dropbox: se
/// canjea el token por uno de acceso y se revoca (revoca también el de refresco). OneDrive: Microsoft no expone una
/// revocación por token (la oficina retira el permiso en su cuenta). Nunca toca archivos.
/// </summary>
public sealed class CloudProviderTokenRevoker(
    IHttpClientFactory clients,
    IServiceProvider services,
    IOptions<DropboxOptions> dropboxOptions,
    ILogger<CloudProviderTokenRevoker> logger
) : ICloudProviderTokenRevoker
{
    public async Task<CloudProviderRevocationOutcome> RevokeAsync(
        string provider,
        string protectedRefreshToken,
        CancellationToken ct
    )
    {
        if (provider == CloudProviderIds.OneDrive)
            return CloudProviderRevocationOutcome.NotSupported;
        if (
            string.IsNullOrEmpty(protectedRefreshToken)
            || !services
                .GetRequiredService<ISecretProtector>()
                .TryUnprotect(protectedRefreshToken, out var refreshToken, out _)
        )
            return CloudProviderRevocationOutcome.Failed;
        try
        {
            var revoked = provider switch
            {
                CloudProviderIds.GoogleDrive => await RevokeGoogleAsync(refreshToken, ct),
                CloudProviderIds.Dropbox => await RevokeDropboxAsync(refreshToken, ct),
                _ => false,
            };
            return revoked ? CloudProviderRevocationOutcome.Revoked : CloudProviderRevocationOutcome.Failed;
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

    private async Task<bool> RevokeGoogleAsync(string refreshToken, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://oauth2.googleapis.com/revoke")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["token"] = refreshToken }),
        };
        using var response = await clients.CreateClient("google-drive-oauth").SendAsync(request, ct);
        return response.IsSuccessStatusCode;
    }

    private async Task<bool> RevokeDropboxAsync(string refreshToken, CancellationToken ct)
    {
        var config = dropboxOptions.Value;
        using var tokenResponse = await clients
            .CreateClient("dropbox-oauth")
            .PostAsync(
                "https://api.dropbox.com/oauth2/token",
                new FormUrlEncodedContent(
                    new Dictionary<string, string>
                    {
                        ["client_id"] = config.ClientId,
                        ["client_secret"] = config.ClientSecret,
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

    private sealed record AccessTokenResponse([property: JsonPropertyName("access_token")] string? AccessToken);
}
