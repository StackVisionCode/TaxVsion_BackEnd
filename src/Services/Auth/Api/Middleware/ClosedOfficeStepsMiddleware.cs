using BuildingBlocks.ActorTypeAuthorization;
using TaxVision.Auth.Api.Common;

namespace TaxVision.Auth.Api.Middleware;

/// <summary>
/// CP-09: en el host de una oficina cerrada, configurar el MFA exigido o cambiar la contraseña pendiente solo lo hacen
/// su cliente del portal y su administrador, con el token de ese paso; al terminar, la renovación les da el de solo
/// descarga o solo exportación. Para cualquier otro la ruta sigue inactiva (404). Va justo tras la autenticación.
/// </summary>
public sealed class ClosedOfficeStepsMiddleware(RequestDelegate next)
{
    public static readonly IReadOnlyList<(string Method, string Path)> Steps =
    [
        ("POST", "/auth/mfa/totp/setup"),
        ("POST", "/auth/mfa/totp/confirm"),
        ("POST", "/auth/password/change"),
    ];

    public Task InvokeAsync(HttpContext context, IResolvedTenantContext tenant)
    {
        if (!tenant.ExportWindowOnly || !IsStep(context.Request) || IsPendingPerson(context, tenant.ResolvedTenantId))
            return next(context);

        context.Response.StatusCode = StatusCodes.Status404NotFound;
        return Task.CompletedTask;
    }

    private static bool IsStep(HttpRequest request) =>
        Steps.Any(step =>
            string.Equals(step.Method, request.Method, StringComparison.OrdinalIgnoreCase)
            && request.Path.Equals(step.Path, StringComparison.OrdinalIgnoreCase)
        );

    private static bool IsPendingPerson(HttpContext context, Guid? closedTenantId) =>
        context.User.GetActorType() is ActorType.CustomerPortal or ActorType.TenantAdmin
        && context.User.TryGetTenantId(out var tenantId)
        && tenantId == closedTenantId
        && (
            MfaEnrollmentToken.IsPending(context.User)
                && MfaEnrollmentToken.IsAllowed(context.Request.Method, context.Request.Path)
            || PasswordChangeToken.IsRequired(context.User)
                && PasswordChangeToken.IsAllowed(context.Request.Method, context.Request.Path)
        );
}
