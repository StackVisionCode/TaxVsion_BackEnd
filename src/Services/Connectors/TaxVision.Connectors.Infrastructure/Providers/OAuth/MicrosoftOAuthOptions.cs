namespace TaxVision.Connectors.Infrastructure.Providers.OAuth;

/// <summary>
/// Credenciales del app registration de Microsoft Graph compartido por TaxVision (uno para todos
/// los tenants) — nunca por-tenant. TenantId "common" acepta cuentas de cualquier organización.
/// Mail.Send es DELEGADO (D3 §5.2 del design doc de OAuth send) — no requiere admin-consent por
/// default; AADSTS90094 solo aparece como fallback si el tenant tiene conditional access
/// restrictivo (ver AdminConsentEndpointTemplate).
/// </summary>
public sealed class MicrosoftOAuthOptions
{
    public const string SectionName = "Connectors:OAuth:Microsoft";

    public string ClientId { get; set; } = string.Empty;
    public string ClientSecret { get; set; } = string.Empty;
    public string TenantId { get; set; } = "common";
    public string TokenEndpointTemplate { get; set; } = "https://login.microsoftonline.com/{0}/oauth2/v2.0/token";

    // User.Read: sin él, leer /me (para resolver el buzón del guard de identidad) devuelve 401/403 —
    // Mail.Read NO autoriza el perfil del usuario. Es un permiso delegado por defecto (sin admin-consent).
    // Mail.ReadWrite: responder vía borrador (createReply → send) para conocer el Message-ID enviado y
    // correlacionar sus rebotes; sin él se cae a /reply sin id. Delegado, sin admin-consent.
    public string Scope { get; set; } =
        "https://graph.microsoft.com/Mail.Read https://graph.microsoft.com/Mail.ReadWrite https://graph.microsoft.com/Mail.Send https://graph.microsoft.com/User.Read offline_access";

    public string AuthorizationEndpointTemplate { get; set; } =
        "https://login.microsoftonline.com/{0}/oauth2/v2.0/authorize";
    public string AdminConsentEndpointTemplate { get; set; } = "https://login.microsoftonline.com/{0}/adminconsent";

    /// <summary>Debe matchear byte a byte el redirect_uri configurado en el app registration de Microsoft y el usado en ExchangeAuthorizationCodeAsync.</summary>
    public string RedirectUri { get; set; } = string.Empty;
    public string AdminConsentRedirectUri { get; set; } = string.Empty;

    public string UserInfoEndpoint { get; set; } = "https://graph.microsoft.com/v1.0/me?$select=mail,userPrincipalName";

    /// <summary>CP-05: cierra las sesiones del usuario (lo más cercano a revocar en Microsoft).</summary>
    public string RevokeSignInSessionsEndpoint { get; set; } =
        "https://graph.microsoft.com/v1.0/me/revokeSignInSessions";

    /// <summary>Permiso delegado que exige revokeSignInSessions (solo cuentas de trabajo).</summary>
    public const string RevokeSessionsScope = "https://graph.microsoft.com/User.RevokeSessions.All";

    public string TokenEndpoint => string.Format(TokenEndpointTemplate, TenantId);
    public string AuthorizationEndpoint => string.Format(AuthorizationEndpointTemplate, TenantId);
    public string AdminConsentEndpoint => string.Format(AdminConsentEndpointTemplate, TenantId);
}
