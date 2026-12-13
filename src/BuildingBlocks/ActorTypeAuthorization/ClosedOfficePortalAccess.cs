using System.Security.Claims;

namespace BuildingBlocks.ActorTypeAuthorization;

/// <summary>
/// CP-09 (D-91): acceso del cliente del portal a una oficina cerrada, durante su plazo de descarga. Auth lo emite con la
/// audiencia normal y una marca; el Gateway, CloudStorage y Billing solo lo aceptan en esta lista cerrada de lectura y descarga
/// de sus propios documentos y recibos. Pieza aditiva: un token sin la marca no cambia en nada.
/// </summary>
public static class ClosedOfficePortalAccess
{
    public const string ClaimType = "portal_access";
    public const string DownloadOnly = "download_only";

    /// <summary>Código del 403 cuando el token de solo descarga intenta usar otra cosa.</summary>
    public const string ErrorCode = "Tenant.PortalDownloadOnly";

    public const string ErrorMessage = "This office is closed. You can only download your documents and receipts.";

    /// <summary>Lista cerrada: listar y descargar los archivos y facturas propios, más la sesión. <c>{x}</c> es un segmento.</summary>
    public static readonly IReadOnlyList<(string Method, string Path)> AllowedRoutes =
    [
        ("GET", "/storage/files"),
        ("POST", "/storage/files/{fileId}/download-url"),
        ("POST", "/storage/files/zip"),
        ("GET", "/billing/portal/invoices"),
        ("GET", "/auth/me"),
        ("GET", "/auth/session-policy"),
        ("POST", "/auth/logout"),
    ];

    /// <summary>La marca, en cualquier token: siempre acota.</summary>
    public static bool HasMark(ClaimsPrincipal user) => user.HasClaim(ClaimType, DownloadOnly);

    /// <summary>La marca solo abre algo en el token de un cliente del portal.</summary>
    public static bool IsDownloadOnly(ClaimsPrincipal user) =>
        HasMark(user) && user.GetActorType() == ActorType.CustomerPortal;

    public static bool IsAllowed(string method, string path) =>
        AllowedRoutes.Any(route =>
            string.Equals(route.Method, method, StringComparison.OrdinalIgnoreCase) && Matches(route.Path, path)
        );

    // Plantilla contra ruta concreta, segmento a segmento; un {parámetro} acepta cualquier segmento no vacío.
    private static bool Matches(string template, string path)
    {
        var expected = template.Split('/');
        var actual = path.TrimEnd('/').Split('/');
        if (expected.Length != actual.Length)
            return false;

        for (var i = 0; i < expected.Length; i++)
        {
            var isParameter = expected[i].StartsWith('{') && expected[i].EndsWith('}');
            if (
                isParameter
                    ? actual[i].Length == 0
                    : !string.Equals(expected[i], actual[i], StringComparison.OrdinalIgnoreCase)
            )
                return false;
        }

        return true;
    }
}
