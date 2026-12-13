using BuildingBlocks.Platform;
using BuildingBlocks.Results;
using BuildingBlocks.Web.RateLimiting;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using TaxVision.Connectors.Application.Accounts;
using TaxVision.Connectors.Application.Common;
using TaxVision.Connectors.Application.OAuth;
using TaxVision.Connectors.Domain.Shared;
using Wolverine;

namespace TaxVision.Connectors.Api.Controllers;

/// <summary>
/// Google/Microsoft redirigen el navegador acá tras el consentimiento (D3 §12.4) — público, no hay
/// forma de mandar un Bearer token en un redirect de 302. La identidad del caller viene enteramente
/// de <c>state</c> (CSRF, un solo uso, ver <see cref="IOAuthConnectStateStore"/>), nunca de query
/// params del proveedor. Siempre termina en una redirección al frontend, nunca en un JSON de error —
/// esta ruta la visita el navegador del usuario, no un fetch.
/// </summary>
[ApiController]
[AllowAnonymous]
[Route("connectors/oauth/callback")]
public sealed class OAuthCallbackController(
    IMessageBus bus,
    IOAuthConnectStateStore stateStore,
    IOptions<ConnectorsPortalOptions> portalOptions,
    IPlatformSettings platform,
    ILogger<OAuthCallbackController> logger
) : ControllerBase
{
    private const string CallbackExemptReason =
        "Endpoint anonimo (sin JWT, redirect-only visitado por el navegador tras el consentimiento) "
        + "— TieredRateLimitEvaluator solo soporta particion por Tenant/User, asi que [RateLimit] "
        + "fallaria abierto aqui. Autorizado enteramente por el state CSRF de un solo uso que "
        + "IOAuthConnectStateStore consume atomicamente (replay imposible); no tiene limiter nativo "
        + "previo que preservar, mismo criterio que JwksController.Jwks de Signature (Fase 4.7) — no "
        + "se le agrega proteccion nueva fuera del alcance de esta migracion.";

    [HttpGet("gmail")]
    [RateLimitExempt(CallbackExemptReason)]
    public Task<IActionResult> Gmail(
        [FromQuery] string? code,
        [FromQuery] string? state,
        [FromQuery] string? error,
        CancellationToken ct
    ) => HandleAsync(ProviderCode.Gmail, code, state, error, ct);

    [HttpGet("graph")]
    [RateLimitExempt(CallbackExemptReason)]
    public Task<IActionResult> Graph(
        [FromQuery] string? code,
        [FromQuery] string? state,
        [FromQuery] string? error,
        [FromQuery(Name = "error_description")] string? errorDescription,
        CancellationToken ct
    ) => HandleAsync(ProviderCode.Graph, code, state, error, ct, errorDescription);

    private async Task<IActionResult> HandleAsync(
        ProviderCode providerCode,
        string? code,
        string? state,
        string? error,
        CancellationToken ct,
        string? errorDescription = null
    )
    {
        // El state se consume primero: hasta un error vuelve al subdominio (o al puerto local) donde se inició.
        var connectState = string.IsNullOrWhiteSpace(state) ? null : await stateStore.ConsumeAsync(state, ct);
        var redirectBase = ReturnBaseOf(connectState);

        if (!string.IsNullOrWhiteSpace(error))
        {
            // AADSTS90094/consent_required: la política del tenant de Microsoft bloqueó el
            // consentimiento delegado — es el disparador real para ofrecer el fallback de
            // admin-consent (D3 §12.6), no un error genérico.
            logger.LogInformation(
                "OAuth connect callback ({Provider}) returned an error: {Error} {Description}",
                providerCode,
                error,
                errorDescription
            );
            return Redirect(BuildRedirect("connectors_error", error, redirectBase));
        }

        if (string.IsNullOrWhiteSpace(state) || string.IsNullOrWhiteSpace(code))
            return Redirect(BuildRedirect("connectors_error", "invalid_request", redirectBase));

        if (connectState is null || connectState.ProviderCode != providerCode)
            return Redirect(BuildRedirect("connectors_error", "invalid_state", redirectBase));

        Result<CompleteOAuthConnectResult> result;
        try
        {
            result = await bus.InvokeAsync<Result<CompleteOAuthConnectResult>>(
                new CompleteOAuthConnectCommand(
                    connectState.TenantId,
                    providerCode,
                    connectState.InitiatedByUserId,
                    code,
                    connectState.InitiatorEmail,
                    connectState.AsOffice,
                    connectState.InitiatorIsPlatformAdmin,
                    connectState.CodeVerifier,
                    connectState.ClientId
                ),
                ct
            );
        }
        catch (ConflictException ex)
        {
            // CON-18: el navegador vuelve al CRM con un error, nunca con un 409 en JSON.
            logger.LogWarning(
                "OAuth connect exchange ({Provider}) hit a concurrency conflict: {Code}",
                providerCode,
                ex.Code
            );
            return Redirect(BuildRedirect("connectors_error", "conflict", redirectBase));
        }

        if (result.IsFailure)
        {
            logger.LogWarning(
                "OAuth connect exchange failed ({Provider}): {Code} {Message}",
                providerCode,
                result.Error.Code,
                result.Error.Message
            );
            // Código específico (no "exchange_failed" genérico) para que el frontend explique qué pasó
            // — sobre todo el guard de identidad (conectaste un buzón que no es tu email de login).
            return Redirect(BuildRedirect("connectors_error", MapErrorCode(result.Error.Code), redirectBase));
        }

        return Redirect(
            $"{BuildRedirect("connectors_connected", "true", redirectBase)}&accountId={result.Value.AccountId}"
        );
    }

    /// <summary>
    /// Admin-consent fallback (D3 §12.6) — el admin del tenant de Microsoft vuelve acá tras otorgar
    /// (o rechazar) el consentimiento a nivel organización. No hay nada que persistir del lado de
    /// Connectors: el consentimiento ya quedó registrado en Entra ID, esto solo le confirma al
    /// frontend que puede reintentar el connect normal (D3 §12.4) sin toparse con AADSTS90094.
    /// </summary>
    [HttpGet("~/connectors/oauth/admin-consent-callback")]
    [RateLimitExempt(CallbackExemptReason)]
    public async Task<IActionResult> AdminConsentCallback(
        [FromQuery] string? state,
        [FromQuery] string? error,
        [FromQuery(Name = "admin_consent")] string? adminConsent,
        CancellationToken ct
    )
    {
        var connectState = string.IsNullOrWhiteSpace(state) ? null : await stateStore.ConsumeAsync(state, ct);
        var redirectBase = ReturnBaseOf(connectState);

        if (!string.IsNullOrWhiteSpace(error))
            return Redirect(BuildRedirect("connectors_error", error, redirectBase));

        if (string.IsNullOrWhiteSpace(state))
            return Redirect(BuildRedirect("connectors_error", "invalid_request", redirectBase));

        if (connectState is null)
            return Redirect(BuildRedirect("connectors_error", "invalid_state", redirectBase));

        var granted = string.Equals(adminConsent, "True", StringComparison.OrdinalIgnoreCase);
        return Redirect(BuildRedirect("connectors_admin_consent", granted ? "true" : "false", redirectBase));
    }

    // Subdominio de la oficina (o localhost con su puerto en local) validado; sin state válido, el BaseUrl.
    private string ReturnBaseOf(OAuthConnectState? connectState) =>
        OAuthReturnRedirectPolicy.Resolve(
            connectState?.ReturnOrigin,
            portalOptions.Value.BaseUrl,
            platform.Current.BaseDomain
        );

    private static string BuildRedirect(string key, string value, string baseUrl) =>
        $"{baseUrl.TrimEnd('/')}?{key}={Uri.EscapeDataString(value)}";

    /// <summary>Traduce el código de error del dominio a un slug estable que el frontend mapea a un mensaje en inglés.</summary>
    private static string MapErrorCode(string code) =>
        code switch
        {
            "Connectors.EmailIdentity.Mismatch" => "identity_mismatch",
            "Connectors.EmailIdentity.MissingInitiator" => "identity_unknown",
            "CompleteOAuthConnectHandler.AlreadyConnected" => "already_connected",
            "CompleteOAuthConnectHandler.MissingRefreshToken" => "consent_incomplete",
            ConnectInitiatorGuard.InactiveCode => "initiator_inactive",
            MailboxCapacity.LimitReachedCode => "mailbox_limit_reached",
            _ => "exchange_failed",
        };
}
