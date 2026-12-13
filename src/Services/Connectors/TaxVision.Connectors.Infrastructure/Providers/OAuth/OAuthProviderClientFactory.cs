using BuildingBlocks.Results;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TaxVision.Connectors.Application.OAuth;
using TaxVision.Connectors.Application.Platform.Providers;
using TaxVision.Connectors.Domain.Shared;

namespace TaxVision.Connectors.Infrastructure.Providers.OAuth;

/// <summary>
/// Arma el cliente con la app que toca: la vigente para conectar, la de cada buzón para todo lo demás. De la
/// configuración salen las direcciones y los permisos; de la app guardada, el client id, el secreto y el directorio.
/// </summary>
public sealed class OAuthProviderClientFactory(
    IHttpClientFactory httpClients,
    IMailProviderApps apps,
    IOptions<GoogleOAuthOptions> google,
    IOptions<MicrosoftOAuthOptions> microsoft,
    ILoggerFactory loggers
) : IOAuthProviderClientFactory
{
    public Result<IOAuthProviderClient> Resolve(ProviderCode providerCode)
    {
        var supported = Supported(providerCode);
        if (supported.IsFailure)
            return Result.Failure<IOAuthProviderClient>(supported.Error);

        var app = apps.Current(providerCode);
        return app.IsFailure ? Result.Failure<IOAuthProviderClient>(app.Error) : Result.Success(ClientFor(app.Value));
    }

    public async Task<Result<IOAuthProviderClient>> ResolveAsync(
        ProviderCode providerCode,
        string clientId,
        CancellationToken ct = default
    )
    {
        var supported = Supported(providerCode);
        if (supported.IsFailure)
            return Result.Failure<IOAuthProviderClient>(supported.Error);

        var app = await apps.FindAsync(providerCode, clientId, ct);
        return app.IsFailure ? Result.Failure<IOAuthProviderClient>(app.Error) : Result.Success(ClientFor(app.Value));
    }

    /// <summary>Consentimiento del administrador: siempre para la app vigente.</summary>
    public IMicrosoftAdminConsentClient CurrentMicrosoft()
    {
        var app = apps.Current(ProviderCode.Graph);
        return MicrosoftClient(app.IsSuccess ? WithApp(microsoft.Value, app.Value) : microsoft.Value);
    }

    private IOAuthProviderClient ClientFor(MailAppCredentials app) =>
        app.Provider == ProviderCode.Gmail
            ? new GoogleOAuthClient(
                httpClients.CreateClient(nameof(GoogleOAuthClient)),
                Options.Create(WithApp(google.Value, app)),
                loggers.CreateLogger<GoogleOAuthClient>()
            )
            : MicrosoftClient(WithApp(microsoft.Value, app));

    private MicrosoftOAuthClient MicrosoftClient(MicrosoftOAuthOptions options) =>
        new(
            httpClients.CreateClient(nameof(MicrosoftOAuthClient)),
            Options.Create(options),
            loggers.CreateLogger<MicrosoftOAuthClient>()
        );

    private static GoogleOAuthOptions WithApp(GoogleOAuthOptions options, MailAppCredentials app) =>
        new()
        {
            ClientId = app.ClientId,
            ClientSecret = app.ClientSecret,
            TokenEndpoint = options.TokenEndpoint,
            AuthorizationEndpoint = options.AuthorizationEndpoint,
            Scope = options.Scope,
            RedirectUri = options.RedirectUri,
            UserInfoEndpoint = options.UserInfoEndpoint,
        };

    private static MicrosoftOAuthOptions WithApp(MicrosoftOAuthOptions options, MailAppCredentials app) =>
        new()
        {
            ClientId = app.ClientId,
            ClientSecret = app.ClientSecret,
            TenantId = app.DirectoryId,
            TokenEndpointTemplate = options.TokenEndpointTemplate,
            Scope = options.Scope,
            AuthorizationEndpointTemplate = options.AuthorizationEndpointTemplate,
            AdminConsentEndpointTemplate = options.AdminConsentEndpointTemplate,
            RedirectUri = options.RedirectUri,
            AdminConsentRedirectUri = options.AdminConsentRedirectUri,
            UserInfoEndpoint = options.UserInfoEndpoint,
            RevokeSignInSessionsEndpoint = options.RevokeSignInSessionsEndpoint,
        };

    private static Result Supported(ProviderCode providerCode) =>
        providerCode switch
        {
            ProviderCode.Gmail or ProviderCode.Graph => Result.Success(),
            ProviderCode.Imap => Result.Failure(
                new Error("OAuthProviderClientFactory.NotSupported", "IMAP accounts do not use OAuth refresh.")
            ),
            _ => Result.Failure(
                new Error(
                    "OAuthProviderClientFactory.UnknownProvider",
                    $"No OAuth client registered for provider {providerCode}."
                )
            ),
        };
}
