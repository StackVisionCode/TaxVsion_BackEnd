namespace TaxVision.Auth.Domain.RefreshTokens;

/// <summary>
/// Superficie dueña de una cadena de refresh dentro de una sesión. El CRM (o el portal) y el Account del
/// Landing comparten el <c>sid</c> pero rotan cadenas separadas: revocar la sesión corta ambas, y el
/// logout del Account solo la suya.
/// </summary>
public enum SessionSurface
{
    /// <summary>CRM del staff o portal del cliente: la sesión de siempre.</summary>
    Workspace = 0,

    /// <summary>Account del Landing (gestión de la suscripción del TenantAdmin).</summary>
    Account = 1,

    /// <summary>
    /// App móvil del cliente, con sesión y cadena propias. Su refresh no pasa por el binding de host de la web,
    /// así que un token web nunca se renueva por la ruta móvil ni al revés.
    /// </summary>
    Mobile = 2,

    /// <summary>App de soporte de plataforma (PlatformAdmin), con rutas y cadena propias.</summary>
    SupportMobile = 3,

    /// <summary>App móvil del CRM (staff de la oficina), con rutas y cadena propias.</summary>
    CrmMobile = 4,

    /// <summary>Consola web de plataforma (V2-F4-L01): solo el operador, siempre con MFA, con rutas y cadena propias.</summary>
    PlatformConsole = 5,
}

public static class SessionSurfaceExtensions
{
    /// <summary>Las tres apps: canal móvil, sin binding de host y con caducidad absoluta de sesión.</summary>
    public static bool IsApp(this SessionSurface surface) =>
        surface is SessionSurface.Mobile or SessionSurface.SupportMobile or SessionSurface.CrmMobile;
}
