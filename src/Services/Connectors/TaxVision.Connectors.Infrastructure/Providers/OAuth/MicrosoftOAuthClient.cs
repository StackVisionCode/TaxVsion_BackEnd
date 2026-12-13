using System.Net.Http.Json;
using System.Text.Json.Serialization;
using BuildingBlocks.Security;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TaxVision.Connectors.Application.OAuth;
using TaxVision.Connectors.Domain.Shared;

namespace TaxVision.Connectors.Infrastructure.Providers.OAuth;

/// <summary>Refresh_token grant y authorization_code grant (flujo de conectar cuenta) contra el token endpoint v2 de Microsoft identity platform (Graph) — mismo endpoint, distinto grant_type.</summary>
public sealed class MicrosoftOAuthClient(
    HttpClient httpClient,
    IOptions<MicrosoftOAuthOptions> options,
    ILogger<MicrosoftOAuthClient> logger
) : IOAuthProviderClient, IMicrosoftAdminConsentClient
{
    public ProviderCode ProviderCode => ProviderCode.Graph;
    public string ClientId => options.Value.ClientId;
    public string ConfiguredScope => options.Value.Scope;
    public string RedirectUri => options.Value.RedirectUri;

    public Task<OAuthTokenGrant> RefreshAccessTokenAsync(
        string refreshToken,
        string grantedScope,
        CancellationToken ct = default
    )
    {
        var config = options.Value;
        return SendTokenRequestAsync(
            new Dictionary<string, string>
            {
                ["client_id"] = config.ClientId,
                ["client_secret"] = config.ClientSecret,
                ["refresh_token"] = refreshToken,
                ["grant_type"] = "refresh_token",
                ["scope"] = grantedScope,
            },
            ct
        );
    }

    public Task<OAuthTokenGrant> ExchangeAuthorizationCodeAsync(
        string code,
        string redirectUri,
        string? codeVerifier = null,
        CancellationToken ct = default
    )
    {
        var config = options.Value;
        var parameters = new Dictionary<string, string>
        {
            ["client_id"] = config.ClientId,
            ["client_secret"] = config.ClientSecret,
            ["code"] = code,
            ["redirect_uri"] = redirectUri,
            ["grant_type"] = "authorization_code",
            ["scope"] = config.Scope,
        };
        if (codeVerifier is not null)
            parameters["code_verifier"] = codeVerifier;
        return SendTokenRequestAsync(parameters, ct);
    }

    public async Task<string> GetAuthorizedEmailAddressAsync(string accessToken, CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, options.Value.UserInfoEndpoint);
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);

        HttpResponseMessage response;
        try
        {
            response = await httpClient.SendAsync(request, ct);
        }
        catch (HttpRequestException ex)
        {
            throw new OAuthProviderException("Microsoft /me request failed (network error).", ex);
        }

        if (!response.IsSuccessStatusCode)
            throw new OAuthProviderException($"Microsoft /me request returned HTTP {(int)response.StatusCode}.");

        MicrosoftUserInfoResponse? payload;
        try
        {
            payload = await response.Content.ReadFromJsonAsync<MicrosoftUserInfoResponse>(ct);
        }
        catch (System.Text.Json.JsonException ex)
        {
            throw new OAuthProviderException("Microsoft /me response was unparseable.", ex);
        }

        // 'mail' es null para algunas cuentas (p. ej. cuentas personales sin buzón Exchange
        // configurado con esa propiedad) — userPrincipalName es el fallback documentado por Microsoft.
        var email = payload?.Mail ?? payload?.UserPrincipalName;
        if (string.IsNullOrWhiteSpace(email))
            throw new OAuthProviderException("Microsoft /me response was missing mail and userPrincipalName.");

        return email;
    }

    public string BuildAuthorizationUrl(string state, string codeChallenge)
    {
        var config = options.Value;
        var query = string.Join(
            '&',
            $"client_id={Uri.EscapeDataString(config.ClientId)}",
            $"redirect_uri={Uri.EscapeDataString(config.RedirectUri)}",
            "response_type=code",
            $"scope={Uri.EscapeDataString(config.Scope)}",
            $"state={Uri.EscapeDataString(state)}",
            $"code_challenge={Uri.EscapeDataString(codeChallenge)}",
            $"code_challenge_method={Pkce.ChallengeMethod}"
        );
        return $"{config.AuthorizationEndpoint}?{query}";
    }

    /// <summary>
    /// CP-05: Microsoft no revoca un refresh token suelto. Con el mismo refresh se pide un token para
    /// User.RevokeSessions.All y se llama a revokeSignInSessions, que invalida los refresh tokens del usuario. Sin ese
    /// permiso (cuenta personal o sin consentimiento) lanza: el token local se borra igual y el usuario retira la app
    /// en myaccount.microsoft.com.
    /// </summary>
    public async Task RevokeAsync(string refreshToken, CancellationToken ct = default)
    {
        var config = options.Value;
        var grant = await SendTokenRequestAsync(
            new Dictionary<string, string>
            {
                ["client_id"] = config.ClientId,
                ["client_secret"] = config.ClientSecret,
                ["refresh_token"] = refreshToken,
                ["grant_type"] = "refresh_token",
                ["scope"] = MicrosoftOAuthOptions.RevokeSessionsScope,
            },
            ct
        );

        using var request = new HttpRequestMessage(HttpMethod.Post, config.RevokeSignInSessionsEndpoint);
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue(
            "Bearer",
            grant.AccessToken
        );
        HttpResponseMessage response;
        try
        {
            response = await httpClient.SendAsync(request, ct);
        }
        catch (HttpRequestException ex)
        {
            throw new OAuthProviderException("Microsoft revokeSignInSessions failed (network error).", ex);
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
                throw new OAuthProviderException(
                    $"Microsoft revokeSignInSessions returned HTTP {(int)response.StatusCode}."
                );
        }
    }

    public string BuildAdminConsentUrl(string state)
    {
        var config = options.Value;
        var query = string.Join(
            '&',
            $"client_id={Uri.EscapeDataString(config.ClientId)}",
            $"redirect_uri={Uri.EscapeDataString(config.AdminConsentRedirectUri)}",
            $"state={Uri.EscapeDataString(state)}"
        );
        return $"{config.AdminConsentEndpoint}?{query}";
    }

    private async Task<OAuthTokenGrant> SendTokenRequestAsync(
        Dictionary<string, string> parameters,
        CancellationToken ct
    )
    {
        var config = options.Value;
        var body = new FormUrlEncodedContent(parameters);

        HttpResponseMessage response;
        try
        {
            response = await httpClient.PostAsync(config.TokenEndpoint, body, ct);
        }
        catch (HttpRequestException ex)
        {
            throw new OAuthProviderException("Microsoft OAuth token request failed (network error).", ex);
        }

        if (!response.IsSuccessStatusCode)
            throw await BuildTokenErrorAsync(response, ct);

        MicrosoftTokenResponse? payload;
        try
        {
            payload = await response.Content.ReadFromJsonAsync<MicrosoftTokenResponse>(ct);
        }
        catch (System.Text.Json.JsonException ex)
        {
            throw new OAuthProviderException("Microsoft OAuth token request returned an unparseable response.", ex);
        }

        if (payload is null || string.IsNullOrEmpty(payload.AccessToken))
            throw new OAuthProviderException("Microsoft OAuth token response was missing access_token.");

        return new OAuthTokenGrant(payload.AccessToken, payload.RefreshToken, payload.ExpiresInSeconds);
    }

    /// <summary>
    /// Entra devuelve <c>invalid_grant</c> (refresh token vencido por inactividad AADSTS700082,
    /// revocado por cambio de contraseña AADSTS50173, consentimiento retirado AADSTS65001) y, cuando
    /// Conditional Access o MFA exigen al usuario, <c>interaction_required</c>/<c>consent_required</c>/
    /// <c>login_required</c>. Todos se arreglan reconectando.
    /// </summary>
    private static readonly HashSet<string> ReconnectErrors =
    [
        "invalid_grant",
        "interaction_required",
        "consent_required",
        "login_required",
    ];

    /// <summary>
    /// Problema de la app registration, no de la cuenta: el caso típico es el client secret vencido
    /// en Entra (AADSTS7000222). Reconectar no lo arregla, así que no se pide al usuario.
    /// </summary>
    private static readonly HashSet<string> AppConfigurationErrors = ["invalid_client", "unauthorized_client"];

    private async Task<OAuthProviderException> BuildTokenErrorAsync(HttpResponseMessage response, CancellationToken ct)
    {
        var status = (int)response.StatusCode;
        var error = await OAuthTokenErrorResponse.TryReadAsync(response, ct);
        var code = error?.Error;
        // "AADSTS700082: The refresh token has expired…": solo el código, sin el texto ni los trace ids.
        var aadsts = error?.ErrorDescription?.Split(':', 2)[0].Trim();
        var detail =
            code is null ? ""
            : aadsts is { Length: > 0 } ? $" ({code}, {aadsts})"
            : $" ({code})";
        var message = $"Microsoft OAuth token request returned HTTP {status}{detail}.";

        if (code is not null && AppConfigurationErrors.Contains(code))
            logger.LogError(
                "Microsoft OAuth token request rejected the app credentials ({Error}, {Aadsts}) — check the client id/secret of the Entra app registration.",
                code,
                aadsts
            );
        else
            logger.LogWarning(
                "Microsoft OAuth token request returned HTTP {Status} ({Error}, {Aadsts}).",
                status,
                code,
                aadsts
            );

        return new OAuthProviderException(
            message,
            requiresReconnect: code is not null && ReconnectErrors.Contains(code)
        );
    }

    private sealed record MicrosoftTokenResponse
    {
        [JsonPropertyName("access_token")]
        public string AccessToken { get; init; } = string.Empty;

        // Microsoft rota el refresh_token en casi todas las respuestas (a diferencia de Google).
        [JsonPropertyName("refresh_token")]
        public string? RefreshToken { get; init; }

        [JsonPropertyName("expires_in")]
        public int ExpiresInSeconds { get; init; }
    }

    private sealed record MicrosoftUserInfoResponse
    {
        [JsonPropertyName("mail")]
        public string? Mail { get; init; }

        [JsonPropertyName("userPrincipalName")]
        public string? UserPrincipalName { get; init; }
    }
}
