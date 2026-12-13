using TaxVision.Connectors.Domain.Shared;

namespace TaxVision.Connectors.Application.Accounts;

/// <summary>
/// Completa el flujo de conectar cuenta (D3 §12) tras el callback de autorización — intercambia el
/// authorization code, resuelve la cuenta y arma la OAuthConnection. TenantId/ProviderCode/InitiatedByUserId
/// vienen del <c>OAuthConnectState</c> consumido por el caller (nunca del query string del callback,
/// que un atacante podría manipular).
/// </summary>
public sealed record CompleteOAuthConnectCommand(
    Guid TenantId,
    ProviderCode ProviderCode,
    Guid InitiatedByUserId,
    string AuthorizationCode,
    // Email del usuario en el sistema (del state) — el buzón autorizado debe coincidir (solo personal).
    string? InitiatorEmail = null,
    // true = buzón de oficina (guard de identidad NO aplica); false = personal (== login).
    bool AsOffice = false,
    // PlatformAdmin no tiene proyección de permisos en el tenant: no pasa por el guard de iniciador activo.
    bool InitiatorIsPlatformAdmin = false,
    // CN-10: verificador PKCE del state.
    string? CodeVerifier = null,
    // App con la que se pidió el permiso (del state); null usa la vigente.
    string? ClientId = null
);

public sealed record CompleteOAuthConnectResult(Guid AccountId, string EmailAddress);
