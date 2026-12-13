using System.Security.Claims;

namespace BuildingBlocks.ActorTypeAuthorization;

/// <summary>
/// Acceso de solo exportación del TenantAdmin de una oficina cerrada durante su ventana de 90 días (V2-F5-L12). Auth
/// lo emite con la audiencia normal y una marca; el Gateway y cada servicio del inventario solo lo aceptan en esta
/// lista cerrada. Pieza aditiva: un token sin la marca no cambia en nada.
/// </summary>
public static class ClosedTenantExportAccess
{
    public const string ClaimType = "tenant_access";
    public const string ExportOnly = "export_only";

    /// <summary>Código del 403 cuando el token de solo exportación intenta usar otra cosa.</summary>
    public const string ErrorCode = "Tenant.ExportOnly";

    public const string ErrorMessage = "This office is closed. Only data exports are available.";

    /// <summary>
    /// CP-03 (D-12): marca del token normal del TenantAdmin de una oficina bloqueada por impago o por prueba vencida,
    /// mientras corre su plazo de cierre. Con ella las acciones de exportación del inventario se saltan el gate de
    /// módulo (la oficina ya no tiene módulos). Sin la marca nada cambia.
    /// </summary>
    public const string BlockedOfficeClaimType = "office_export";

    public const string BlockedOffice = "blocked";

    /// <summary>Inventario de exportaciones del plan (DV2-23 y DV2-23b), más la sesión. <c>{x}</c> es un segmento.</summary>
    public static readonly IReadOnlyList<(string Method, string Path)> AllowedRoutes =
    [
        ("POST", "/storage/files/zip"),
        ("POST", "/storage/files/{fileId}/download-url"),
        ("POST", "/storage/library/files/{fileId}/download-url"),
        ("POST", "/storage/exports/office-files"),
        ("GET", "/tasks/forms/reports/export"),
        ("GET", "/mobile/staff/customers/{customerId}/trips/export"),
        ("POST", "/correspondence/messages/{id}/attachments/{attachmentId}/download"),
        ("GET", "/correspondence/messages/{id}/attachments/{attachmentId}/download-url"),
        ("POST", "/notes/{id}/attachments/{fileId}/download-url"),
        ("POST", "/communication/conversations/{id}/attachments/{fileId}/download-url"),
        ("POST", "/customers/export"),
        // CP-08 (D-45): número fiscal completo, con reautenticación reciente.
        ("POST", "/customers/export/full-tax-ids"),
        ("POST", "/signature/exports/signed-documents"),
        // CP-08 (D-45): exportación de solo lectura de cada módulo de la oficina.
        ("POST", "/billing/exports/invoices"),
        ("POST", "/communication/exports/conversations"),
        ("POST", "/sms/exports/messages"),
        ("POST", "/calendar/exports/appointments"),
        ("POST", "/notes/exports/notes"),
        ("POST", "/financial/exports/movements"),
        ("GET", "/auth/me"),
        ("POST", "/auth/reauthenticate"),
        ("POST", "/auth/logout"),
    ];

    public static bool IsExportOnly(ClaimsPrincipal user) =>
        user.HasClaim(claim => claim.Type == ClaimType && claim.Value == ExportOnly);

    /// <summary>CP-03: la marca de oficina bloqueada solo vale en el token de su TenantAdmin.</summary>
    public static bool IsBlockedOfficeExport(ClaimsPrincipal user) =>
        user.HasClaim(BlockedOfficeClaimType, BlockedOffice) && user.GetActorType() == ActorType.TenantAdmin;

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
