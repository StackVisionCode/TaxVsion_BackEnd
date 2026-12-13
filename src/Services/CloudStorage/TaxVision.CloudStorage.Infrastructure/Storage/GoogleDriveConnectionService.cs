using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using BuildingBlocks.Results;
using BuildingBlocks.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using TaxVision.CloudStorage.Application.Platform.Providers;
using TaxVision.CloudStorage.Application.Providers;
using TaxVision.CloudStorage.Domain.Providers;
using TaxVision.CloudStorage.Infrastructure.Persistence;

namespace TaxVision.CloudStorage.Infrastructure.Storage;

// <summary>Options for configuring Google Drive OAuth.</summary>
public sealed class GoogleDriveOptions
{
    public const string SectionName = "CloudStorage:GoogleDrive";
    public string ClientId { get; set; } = string.Empty;
    public string ClientSecret { get; set; } = string.Empty;
    public string RedirectUri { get; set; } = string.Empty;
    public string FrontendReturnUri { get; set; } = string.Empty;
}

// <summary>Service for connecting a tenant to Google Drive via OAuth.</summary>
public interface IGoogleDriveConnectionService
{
    /// <summary>Sin External Drive falla con <c>Entitlement.FeatureUnavailable</c> y no crea el <c>state</c>.</summary>
    Task<Result<string>> StartAsync(Guid tenantId, Guid userId, string? returnOrigin, CancellationToken ct);

    /// <summary>Tras consumir el <c>state</c> vuelve a comprobar el derecho: sin él no canjea el código ni guarda nada.</summary>
    Task<Result> CompleteAsync(Guid stateId, string code, CancellationToken ct);
    Task<CloudConnectionStatus> GetStatusAsync(Guid tenantId, CancellationToken ct);

    /// <summary>Operación de salida: nunca se bloquea por falta de derecho.</summary>
    Task DisconnectAsync(Guid tenantId, Guid? actorUserId, CancellationToken ct);
}

/// <summary>OAuth Google Drive, con consentimiento drive.file y credenciales cifradas por tenant.</summary>
public sealed class GoogleDriveConnectionService(
    CloudStorageDbContext db,
    IHttpClientFactory clients,
    IServiceProvider services,
    CloudProviderOAuthStateStore states,
    ExternalDriveEntitlement entitlement,
    CloudConnectionCompletion completion,
    CloudConnectionDisconnector disconnector,
    IDriveProviderApps apps,
    IOptions<GoogleDriveOptions> options
) : IGoogleDriveConnectionService
{
    public const string ProviderId = "google-drive";
    private const string Scope = "openid email https://www.googleapis.com/auth/drive.file";

    // <summary>Starts the OAuth flow by creating a nonce and returning the Google authorization URL.</summary>
    public async Task<Result<string>> StartAsync(Guid tenantId, Guid userId, string? returnOrigin, CancellationToken ct)
    {
        var allowed = await entitlement.EnsureEntitledAsync(tenantId, ct);
        if (allowed.IsFailure)
            return Result.Failure<string>(allowed.Error);
        var config = options.Value;
        EnsureConfigured(config);
        var selected = apps.Current(ProviderId);
        if (selected.IsFailure)
            throw new InvalidOperationException("Google Drive OAuth is not configured for this environment.");
        var app = selected.Value;
        // Sin Encryption:MasterKey el token no se puede guardar: fallar aquí, antes del consentimiento.
        _ = services.GetRequiredService<ISecretProtector>();
        var state = await states.IssueAsync(tenantId, userId, ProviderId, returnOrigin, app.ClientId, ct);
        var values = new Dictionary<string, string>
        {
            ["client_id"] = app.ClientId,
            ["redirect_uri"] = config.RedirectUri,
            ["response_type"] = "code",
            ["scope"] = Scope,
            ["state"] = state.Id.ToString("N"),
            ["code_challenge"] = Pkce.ChallengeFor(state.CodeVerifier!),
            ["code_challenge_method"] = Pkce.ChallengeMethod,
            ["access_type"] = "offline",
            ["prompt"] = "consent select_account",
        };
        return Result.Success(
            "https://accounts.google.com/o/oauth2/v2/auth?"
                + string.Join("&", values.Select(x => $"{Uri.EscapeDataString(x.Key)}={Uri.EscapeDataString(x.Value)}"))
        );
    }

    public async Task<Result> CompleteAsync(Guid stateId, string code, CancellationToken ct)
    {
        var state =
            await states.ConsumeAsync(stateId, "google-drive", ct)
            ?? throw new InvalidOperationException("The Google authorization request expired. Please reconnect.");
        var allowed = await entitlement.EnsureEntitledAsync(state.TenantId, ct);
        if (allowed.IsFailure)
            return allowed;

        var config = options.Value;
        EnsureConfigured(config);
        // El código solo lo canjea la app que abrió el consentimiento, aunque entretanto haya cambiado.
        var selected = await apps.FindAsync(ProviderId, state.ClientId, ct);
        if (selected.IsFailure)
            throw new InvalidOperationException("Google Drive OAuth is not configured for this environment.");
        var app = selected.Value;
        using var tokenResponse = await clients
            .CreateClient("google-drive-oauth")
            .PostAsync(
                "https://oauth2.googleapis.com/token",
                new FormUrlEncodedContent(
                    new Dictionary<string, string>
                    {
                        ["client_id"] = app.ClientId,
                        ["client_secret"] = app.ClientSecret,
                        ["code"] = code,
                        ["redirect_uri"] = config.RedirectUri,
                        ["grant_type"] = "authorization_code",
                        // CN-10: PKCE; vacío solo en un intento iniciado antes del cambio.
                        ["code_verifier"] = state.CodeVerifier ?? string.Empty,
                    }
                ),
                ct
            );
        tokenResponse.EnsureSuccessStatusCode();
        var token =
            await tokenResponse.Content.ReadFromJsonAsync<TokenResponse>(cancellationToken: ct)
            ?? throw new InvalidOperationException("Google did not return an OAuth token.");
        if (string.IsNullOrWhiteSpace(token.RefreshToken))
            throw new InvalidOperationException(
                "Google did not return offline access. Revoke the existing grant and reconnect."
            );

        using var profileRequest = new HttpRequestMessage(
            HttpMethod.Get,
            "https://openidconnect.googleapis.com/v1/userinfo"
        );
        profileRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.AccessToken);
        using var profileResponse = await clients.CreateClient("google-drive-oauth").SendAsync(profileRequest, ct);
        profileResponse.EnsureSuccessStatusCode();
        var profile = await profileResponse.Content.ReadFromJsonAsync<ProfileResponse>(cancellationToken: ct);
        if (string.IsNullOrWhiteSpace(profile?.Email) || profile.EmailVerified != true)
            throw new InvalidOperationException("Google did not return a verified email address.");

        var protector = services.GetRequiredService<ISecretProtector>();
        await completion.SaveAsync(
            state,
            ProviderId,
            profile.Email,
            protector.Protect(token.RefreshToken),
            ct,
            Scope,
            app.ClientId
        );
        return Result.Success();
    }

    public async Task<CloudConnectionStatus> GetStatusAsync(Guid tenantId, CancellationToken ct)
    {
        var connection = await db
            .CloudConnections.IgnoreQueryFilters()
            .AsNoTracking()
            .SingleOrDefaultAsync(x => x.TenantId == tenantId && x.Provider == ProviderId, ct);
        return CloudConnectionStatus.From(connection, await entitlement.IsEntitledAsync(tenantId, ct));
    }

    // Revoca en Google, borra la credencial y las carpetas guardadas; deja auditoría.
    public Task DisconnectAsync(Guid tenantId, Guid? actorUserId, CancellationToken ct) =>
        disconnector.DisconnectAsync(tenantId, ProviderId, actorUserId, ct);

    // <summary>Throws if the Google Drive OAuth configuration is missing or incomplete.</summary>
    private static void EnsureConfigured(GoogleDriveOptions config)
    {
        if (string.IsNullOrWhiteSpace(config.RedirectUri) || string.IsNullOrWhiteSpace(config.FrontendReturnUri))
            throw new InvalidOperationException("Google Drive OAuth is not configured for this environment.");
    }

    // <summary>Represents the response from Google's OAuth token endpoint.</summary>
    private sealed record TokenResponse(
        [property: JsonPropertyName("access_token")] string AccessToken,
        [property: JsonPropertyName("refresh_token")] string? RefreshToken
    );

    private sealed record ProfileResponse(
        [property: JsonPropertyName("email")] string? Email,
        [property: JsonPropertyName("email_verified")] bool? EmailVerified
    );
}
