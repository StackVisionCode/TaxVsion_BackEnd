using BuildingBlocks.ActorTypeAuthorization;
using Microsoft.AspNetCore.Authorization;

namespace TaxVision.Auth.Api.Middleware;

/// <summary>Peticiones que ningún control de términos bloquea, ni el de la oficina ni el de cada persona.</summary>
public static class TermsGateExemptions
{
    private static readonly string[] PathPrefixes =
    [
        "/health",
        "/auth/service-token",
        "/auth/.well-known",
        "/openapi",
        "/swagger",
        // El propio endpoint de aceptacion no puede quedar bloqueado por si mismo.
        "/auth/tenant/terms",
        "/auth/onboarding/terms",
        // Quien no quiera aceptar puede salir.
        "/auth/logout",
    ];

    public static bool Applies(HttpContext context) =>
        PathPrefixes.Any(prefix => context.Request.Path.StartsWithSegments(prefix))
        // Los endpoints públicos (login, refresh) pasan aunque la petición traiga un token viejo.
        || context.GetEndpoint()?.Metadata.GetMetadata<IAllowAnonymous>() is not null
        || IsMfaEnrollmentFlow(context)
        || IsPasswordChangeFlow(context)
        || context.User.Identity is not { IsAuthenticated: true }
        // V2-F5-L12: la oficina cerrada ya no acepta términos; su acceso de solo exportación sigue abierto.
        || ClosedTenantExportAccess.IsExportOnly(context.User)
        // CP-09 (D-91): tampoco el cliente del portal que entra solo a descargar.
        || ClosedOfficePortalAccess.HasMark(context.User)
        || context.User.GetActorType() is ActorType.Service or ActorType.PlatformAdmin;

    // El token solo-MFA puede configurar el MFA aunque falten los términos (si no, se bloquean entre sí).
    private static bool IsMfaEnrollmentFlow(HttpContext context) =>
        MfaEnrollmentToken.IsPending(context.User)
        && MfaEnrollmentToken.IsAllowed(context.Request.Method, context.Request.Path);

    // Igual el de cambio de contraseña: no puede aceptar términos (403) y sin esto tampoco cambiarla (409).
    private static bool IsPasswordChangeFlow(HttpContext context) =>
        PasswordChangeToken.IsRequired(context.User)
        && PasswordChangeToken.IsAllowed(context.Request.Method, context.Request.Path);
}
