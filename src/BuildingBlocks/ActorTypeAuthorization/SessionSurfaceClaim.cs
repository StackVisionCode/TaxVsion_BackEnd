using System.Security.Claims;

namespace BuildingBlocks.ActorTypeAuthorization;

/// <summary>
/// Superficie de la sesión que emitió el access token (claim <c>session_surface</c>). Solo informa: a diferencia de
/// <see cref="ClaimNames.Surface"/>, no cierra ningún endpoint. El Gateway la usa para dejar las rutas de plataforma a la
/// consola (V2-F4-L02). Pieza aditiva: un token sin el claim es uno emitido antes de que existiera.
/// </summary>
public static class SessionSurfaceClaim
{
    public const string Type = "session_surface";

    public const string Workspace = "workspace";
    public const string Account = "account";
    public const string Mobile = "mobile";
    public const string SupportMobile = "support_mobile";
    public const string CrmMobile = "crm_mobile";
    public const string PlatformConsole = "platform_console";

    /// <summary>Valor del claim, o null si el token no lo trae.</summary>
    public static string? Of(ClaimsPrincipal principal)
    {
        var raw = principal.FindFirst(Type)?.Value;
        return string.IsNullOrWhiteSpace(raw) ? null : raw;
    }
}
