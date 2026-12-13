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

public sealed class OneDriveOptions
{
    public const string SectionName = "CloudStorage:OneDrive";
    public string ClientId { get; set; } = string.Empty;
    public string ClientSecret { get; set; } = string.Empty;
    public string RedirectUri { get; set; } = string.Empty;
    public string FrontendReturnUri { get; set; } = string.Empty;
}

public interface IOneDriveConnectionService
{
    /// <summary>Sin External Drive falla con <c>Entitlement.FeatureUnavailable</c> y no crea el <c>state</c>.</summary>
    Task<Result<string>> StartAsync(Guid tenantId, Guid userId, string? returnOrigin, CancellationToken ct);

    /// <summary>Tras consumir el <c>state</c> vuelve a comprobar el derecho: sin él no canjea el código ni guarda nada.</summary>
    Task<Result> CompleteAsync(Guid stateId, string code, CancellationToken ct);
    Task<CloudConnectionStatus> GetStatusAsync(Guid tenantId, CancellationToken ct);

    /// <summary>Operación de salida: nunca se bloquea por falta de derecho.</summary>
    Task DisconnectAsync(Guid tenantId, Guid? actorUserId, CancellationToken ct);
}

/// <summary>Microsoft identity OAuth authorization-code flow for tenant OneDrive accounts.</summary>
public sealed class OneDriveConnectionService(
    CloudStorageDbContext db,
    IHttpClientFactory clients,
    IServiceProvider services,
    CloudProviderOAuthStateStore states,
    ExternalDriveEntitlement entitlement,
    CloudConnectionCompletion completion,
    CloudConnectionDisconnector disconnector,
    IDriveProviderApps apps,
    IOptions<OneDriveOptions> options
) : IOneDriveConnectionService
{
    public const string ProviderId = "onedrive";

    // D-93: solo la carpeta de la app (Files.ReadWrite.AppFolder). Las conexiones de antes piden reconectar.
    public const string Scopes = CloudProviderScopes.OneDrive;
    private const string Authority = "https://login.microsoftonline.com/common/oauth2/v2.0";

    public async Task<Result<string>> StartAsync(Guid tenantId, Guid userId, string? returnOrigin, CancellationToken ct)
    {
        var allowed = await entitlement.EnsureEntitledAsync(tenantId, ct);
        if (allowed.IsFailure)
            return Result.Failure<string>(allowed.Error);
        var config = options.Value;
        EnsureConfigured(config);
        var selected = apps.Current(ProviderId);
        if (selected.IsFailure)
            throw new InvalidOperationException("OneDrive OAuth is not configured for this environment.");
        var app = selected.Value;
        // Sin Encryption:MasterKey el token no se puede guardar: fallar aquí, antes del consentimiento.
        _ = services.GetRequiredService<ISecretProtector>();
        var state = await states.IssueAsync(tenantId, userId, ProviderId, returnOrigin, app.ClientId, ct);

        var values = new Dictionary<string, string>
        {
            ["client_id"] = app.ClientId,
            ["response_type"] = "code",
            ["redirect_uri"] = config.RedirectUri,
            ["response_mode"] = "query",
            ["scope"] = Scopes,
            ["state"] = state.Id.ToString("N"),
            ["code_challenge"] = Pkce.ChallengeFor(state.CodeVerifier!),
            ["code_challenge_method"] = Pkce.ChallengeMethod,
            ["prompt"] = "select_account",
        };
        return Result.Success(
            Authority
                + "/authorize?"
                + string.Join(
                    "&",
                    values.Select(pair => $"{Uri.EscapeDataString(pair.Key)}={Uri.EscapeDataString(pair.Value)}")
                )
        );
    }

    public async Task<Result> CompleteAsync(Guid stateId, string code, CancellationToken ct)
    {
        var state =
            await states.ConsumeAsync(stateId, ProviderId, ct)
            ?? throw new InvalidOperationException("The OneDrive authorization request expired. Please reconnect.");
        var allowed = await entitlement.EnsureEntitledAsync(state.TenantId, ct);
        if (allowed.IsFailure)
            return allowed;

        var config = options.Value;
        EnsureConfigured(config);
        // El código solo lo canjea la app que abrió el consentimiento, aunque entretanto haya cambiado.
        var selected = await apps.FindAsync(ProviderId, state.ClientId, ct);
        if (selected.IsFailure)
            throw new InvalidOperationException("OneDrive OAuth is not configured for this environment.");
        var app = selected.Value;
        using var tokenResponse = await clients
            .CreateClient("onedrive-oauth")
            .PostAsync(
                Authority + "/token",
                new FormUrlEncodedContent(
                    new Dictionary<string, string>
                    {
                        ["client_id"] = app.ClientId,
                        ["client_secret"] = app.ClientSecret,
                        ["code"] = code,
                        ["redirect_uri"] = config.RedirectUri,
                        ["grant_type"] = "authorization_code",
                        ["scope"] = Scopes,
                        // CN-10: PKCE; vacío solo en un intento iniciado antes del cambio.
                        ["code_verifier"] = state.CodeVerifier ?? string.Empty,
                    }
                ),
                ct
            );
        tokenResponse.EnsureSuccessStatusCode();
        var token =
            await tokenResponse.Content.ReadFromJsonAsync<TokenResponse>(cancellationToken: ct)
            ?? throw new InvalidOperationException("Microsoft did not return an OAuth token.");
        if (string.IsNullOrWhiteSpace(token.RefreshToken))
            throw new InvalidOperationException(
                "Microsoft did not return offline access. Reconnect and accept the requested permissions."
            );

        using var profileRequest = new HttpRequestMessage(
            HttpMethod.Get,
            "https://graph.microsoft.com/v1.0/me?$select=mail,userPrincipalName"
        );
        profileRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.AccessToken);
        using var profileResponse = await clients.CreateClient("onedrive-graph").SendAsync(profileRequest, ct);
        profileResponse.EnsureSuccessStatusCode();
        var profile = await profileResponse.Content.ReadFromJsonAsync<ProfileResponse>(cancellationToken: ct);
        var email = profile?.Mail ?? profile?.UserPrincipalName;
        if (string.IsNullOrWhiteSpace(email))
            throw new InvalidOperationException("Microsoft Graph did not return the OneDrive account address.");

        var protector = services.GetRequiredService<ISecretProtector>();
        await completion.SaveAsync(
            state,
            ProviderId,
            email,
            protector.Protect(token.RefreshToken),
            ct,
            Scopes,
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

    // Microsoft no expone una revocación por token: se borra la credencial; la oficina retira el permiso en su cuenta.
    public Task DisconnectAsync(Guid tenantId, Guid? actorUserId, CancellationToken ct) =>
        disconnector.DisconnectAsync(tenantId, ProviderId, actorUserId, ct);

    private static void EnsureConfigured(OneDriveOptions config)
    {
        if (string.IsNullOrWhiteSpace(config.RedirectUri) || string.IsNullOrWhiteSpace(config.FrontendReturnUri))
            throw new InvalidOperationException("OneDrive OAuth is not configured for this environment.");
        if (
            !Uri.TryCreate(config.RedirectUri, UriKind.Absolute, out var redirect)
            || (redirect.Scheme != Uri.UriSchemeHttps && !redirect.IsLoopback)
        )
            throw new InvalidOperationException(
                "OneDrive OAuth redirect URL must use HTTPS, except for localhost development."
            );
        if (
            !Uri.TryCreate(config.FrontendReturnUri, UriKind.Absolute, out var frontend)
            || (frontend.Scheme != Uri.UriSchemeHttps && !frontend.IsLoopback)
        )
            throw new InvalidOperationException(
                "OneDrive frontend return URL must use HTTPS, except for localhost development."
            );
    }

    private sealed record TokenResponse(
        [property: JsonPropertyName("access_token")] string AccessToken,
        [property: JsonPropertyName("refresh_token")] string? RefreshToken
    );

    private sealed record ProfileResponse(
        [property: JsonPropertyName("mail")] string? Mail,
        [property: JsonPropertyName("userPrincipalName")] string? UserPrincipalName
    );
}
