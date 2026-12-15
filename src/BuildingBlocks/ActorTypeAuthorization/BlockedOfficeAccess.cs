using System.Security.Claims;

namespace BuildingBlocks.ActorTypeAuthorization;

/// <summary>
/// Sesión del TenantAdmin de una oficina bloqueada por no pagar (suspendida, vencida o cancelada). Entra para pagar,
/// pedir la exportación de sus datos y salir; el Gateway le niega todo lo demás, también escribiendo la dirección a
/// mano. La sesión de Account (donde se paga) no lleva la marca. Pieza aditiva: un token sin la marca no cambia.
/// </summary>
public static class BlockedOfficeAccess
{
    public const string ClaimType = "office_access";
    public const string BillingBlocked = "billing_blocked";

    /// <summary>Mismo código que devuelven el login y la renovación: los fronts ya llevan a la pantalla de bloqueo.</summary>
    public const string ErrorCode = "Auth.SubscriptionInactive";

    public const string ErrorMessage =
        "This office's subscription is inactive. Renew it to use TaxOffix again, or request your data export.";

    /// <summary>Lo único que usa la pantalla de bloqueo. <c>{x}</c> es un segmento.</summary>
    public static readonly IReadOnlyList<(string Method, string Path)> AllowedRoutes =
    [
        // Sesión: quién es, renovar, confirmar identidad y salir. Un login nuevo puede llegar con el token viejo.
        ("GET", "/auth/me"),
        ("GET", "/auth/me/access"),
        ("GET", "/auth/session-policy"),
        ("GET", "/auth/bot-challenge"),
        ("GET", "/auth/tenant-resolution/by-host"),
        ("POST", "/auth/refresh"),
        ("POST", "/auth/logout"),
        ("POST", "/auth/reauthenticate"),
        ("POST", "/auth/login"),
        ("POST", "/auth/mfa/verify"),
        ("POST", "/auth/session/takeover"),
        ("POST", "/auth/session/handoff"),
        ("POST", "/auth/session/from-ticket"),
        ("POST", "/auth/discover-login"),
        // La app móvil del CRM renueva y entra por sus rutas.
        ("POST", "/auth/mobile/crm/login"),
        ("POST", "/auth/mobile/crm/refresh"),
        ("POST", "/auth/mobile/crm/session/takeover"),
        ("POST", "/auth/password/forgot"),
        ("POST", "/auth/password/reset"),
        ("GET", "/auth/password/reset/validate"),
        ("POST", "/auth/password/reset/validate"),
        ("PUT", "/auth/users/me/language"),
        // Términos: la pantalla de aceptación va antes que la de bloqueo.
        ("GET", "/auth/tenant/terms/status"),
        ("GET", "/auth/tenant/terms/mine"),
        ("POST", "/auth/tenant/terms/accept"),
        ("POST", "/auth/tenant/terms/mine/accept"),
        ("GET", "/auth/onboarding/terms/current"),
        ("GET", "/auth/onboarding/terms/{termsVersionId}/content"),
        // Pagar: el estado de la suscripción y el paso a Account.
        ("GET", "/subscriptions/me"),
        ("GET", "/subscriptions/me/status"),
        ("GET", "/subscriptions/me/billing-preference"),
        ("POST", "/auth/account/handoff"),
        // Pedir la exportación de los datos.
        ("GET", "/auth/tenant/export-request"),
        ("POST", "/auth/tenant/export-request"),
        // Marca y ajustes públicos de la pantalla.
        ("GET", "/platform/settings/public"),
        ("GET", "/tenants/branding/system"),
        ("GET", "/tenants/branding/public/{slug}"),
        ("GET", "/tenants/branding/assets/{fileId}"),
        ("GET", "/tenants/{tenantId}/brands/{surface}"),
    ];

    /// <summary>La marca solo vale en el token de un TenantAdmin; nadie más entra a una oficina bloqueada.</summary>
    public static bool IsRestricted(ClaimsPrincipal user) =>
        user.HasClaim(ClaimType, BillingBlocked) && user.GetActorType() == ActorType.TenantAdmin;

    /// <summary>Las rutas de la pantalla y, con la exportación liberada, las descargas del inventario.</summary>
    public static bool IsAllowed(ClaimsPrincipal user, string method, string path) =>
        ClosedTenantExportAccess.Contains(AllowedRoutes, method, path)
        || (ClosedTenantExportAccess.IsExportReleased(user) && ClosedTenantExportAccess.IsExportRoute(method, path));
}
