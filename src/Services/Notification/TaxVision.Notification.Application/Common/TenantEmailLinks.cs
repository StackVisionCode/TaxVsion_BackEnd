namespace TaxVision.Notification.Application.Common;

/// <summary>
/// Base de los links de los correos, per-tenant. Cada oficina vive en su subdominio de plataforma
/// (ej. manfer.taxoffix.io): el CRM (staff) se sirve en la raíz y el portal del cliente bajo
/// <c>ClientPathPrefix</c> (ej. /portal). Si no se pudo resolver el host del tenant se cae al base
/// fijo configurado en <c>PortalOptions</c> — degradado, pero el correo igual sale.
/// </summary>
public static class TenantEmailLinks
{
    /// <summary>Base para links de STAFF (CRM): <c>https://{host}</c>.</summary>
    public static string StaffBase(string? tenantHost, PortalOptions portal) =>
        LocalStaff(portal)
        ?? (string.IsNullOrWhiteSpace(tenantHost) ? portal.BaseUrl.TrimEnd('/') : $"https://{tenantHost}");

    /// <summary>Base para links de CLIENTE (portal): <c>https://{host}{ClientPathPrefix}</c>.</summary>
    public static string ClientBase(string? tenantHost, PortalOptions portal) =>
        LocalClient(portal)
        ?? (
            string.IsNullOrWhiteSpace(tenantHost)
                ? portal.ClientBaseUrl.TrimEnd('/')
                : $"https://{tenantHost}{NormalizePrefix(portal.ClientPathPrefix)}"
        );

    /// <summary>Base de STAFF para links de cuenta: solo el subdominio de la oficina, sin base fijo (D-04).</summary>
    public static string RequiredStaffBase(string host, PortalOptions portal)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        return LocalStaff(portal) ?? $"https://{host}";
    }

    /// <summary>Base de CLIENTE para links de cuenta: solo el subdominio de la oficina, sin base fijo (D-04).</summary>
    public static string RequiredClientBase(string host, PortalOptions portal)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        return LocalClient(portal) ?? $"https://{host}{NormalizePrefix(portal.ClientPathPrefix)}";
    }

    // Solo en local: el CRM y el portal corren en localhost, no en el subdominio de la oficina.
    private static string? LocalStaff(PortalOptions portal) =>
        string.IsNullOrWhiteSpace(portal.LocalStaffBaseUrl) ? null : portal.LocalStaffBaseUrl.TrimEnd('/');

    private static string? LocalClient(PortalOptions portal) =>
        string.IsNullOrWhiteSpace(portal.LocalClientBaseUrl) ? null : portal.LocalClientBaseUrl.TrimEnd('/');

    /// <summary>
    /// Deep-link a la pestaña de documentos del portal (donde el cliente ve "Requested from you"
    /// y sube lo pedido): <c>{ClientBase}/client/documents</c>. Un correo que pide subir un
    /// documento debe llevar AQUÍ, no a la raíz del portal (donde el cliente no ve la solicitud).
    /// </summary>
    public static string ClientDocuments(string? tenantHost, PortalOptions portal) =>
        $"{ClientBase(tenantHost, portal)}/client/documents";

    public static string ClientForms(string? tenantHost, PortalOptions portal) =>
        $"{ClientBase(tenantHost, portal)}/client/forms";

    public static string ClientForm(string? tenantHost, PortalOptions portal, Guid formRequestId) =>
        $"{ClientForms(tenantHost, portal)}/{formRequestId:D}";

    public static string PublicFormAccess(string? tenantHost, PortalOptions portal, string token) =>
        $"{StaffBase(tenantHost, portal)}/f/{token}";

    /// <summary>
    /// Enlace público de firma bajo el subdominio de la oficina:
    /// <c>https://{host}/signature/public/{token}</c>. El firmante es anónimo y la página se
    /// sirve en la raíz del host de la oficina; sin host resuelto cae al base staff fijo.
    /// </summary>
    public static string SigningLink(string? tenantHost, PortalOptions portal, string token) =>
        $"{StaffBase(tenantHost, portal)}/signature/public/{token}";

    /// <summary>
    /// Página de entrega de documentos firmados de Signature bajo el subdominio de la oficina:
    /// <c>https://{host}/d/{token}</c> (y <c>?item={id}</c> para arrancar la descarga de un archivo). No es
    /// un share de CloudStorage: la página pide en el momento una URL firmada de pocos minutos.
    /// </summary>
    public static string SignatureDeliveryPage(
        string? tenantHost,
        PortalOptions portal,
        string token,
        Guid? itemId = null
    ) =>
        $"{StaffBase(tenantHost, portal)}/d/{Uri.EscapeDataString(token)}"
        + (itemId is { } item ? $"?item={item:D}" : string.Empty);

    /// <summary>
    /// Link público de descarga (share-link de CloudStorage) bajo el subdominio de la oficina:
    /// <c>https://{host}/storage/public/{shareToken}?email={email}</c>. El <c>?email</c> lo verifica
    /// el endpoint público contra los recipients del link (visibility ExternalRecipients).
    /// </summary>
    public static string PublicShareDownloadLink(
        string? tenantHost,
        PortalOptions portal,
        string shareToken,
        string email
    ) => $"{StaffBase(tenantHost, portal)}/storage/public/{shareToken}?email={Uri.EscapeDataString(email)}";

    /// <summary>
    /// Página pública branded de un share-link bajo el subdominio de la oficina:
    /// <c>https://{host}/s/{token}?email={email}</c>. A diferencia de <see cref="PublicShareDownloadLink"/>
    /// (302 directo a la descarga), esta lleva al destinatario a la página con marca donde ve el
    /// archivo y descarga desde ahí. El <c>?email</c> lo verifica el backend (visibility ExternalRecipients).
    /// </summary>
    public static string PublicSharePageLink(
        string? tenantHost,
        PortalOptions portal,
        string shareToken,
        string email
    ) => $"{StaffBase(tenantHost, portal)}/s/{shareToken}?email={Uri.EscapeDataString(email)}";

    /// <summary>
    /// Página pública donde se comprueba un PDF sellado por la oficina: <c>https://{host}/verify</c>. Solo con el
    /// subdominio de la oficina (la verificación busca en esa oficina); sin host resuelto, null.
    /// </summary>
    public static string? DocumentVerificationPage(string? tenantHost, PortalOptions portal) =>
        string.IsNullOrWhiteSpace(tenantHost) ? null : $"{RequiredStaffBase(tenantHost, portal)}/verify";

    private static string NormalizePrefix(string? prefix)
    {
        var p = (prefix ?? string.Empty).Trim().TrimEnd('/');
        if (p.Length == 0)
            return string.Empty;
        return p.StartsWith('/') ? p : $"/{p}";
    }
}
