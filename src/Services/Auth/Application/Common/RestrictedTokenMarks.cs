using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Platform.Attestations;
using TaxVision.Auth.Domain.RefreshTokens;
using TaxVision.Auth.Domain.Users;

namespace TaxVision.Auth.Application.Common;

/// <summary>
/// Marcas del token restringido, regla única de toda emisión (sesión, renovación y step-up). En el espacio de
/// trabajo, la consola y la app: cambio obligatorio primero (D-12); si no, enrolamiento del MFA exigido; si no, el
/// aviso del operador sin firmar (DV2-22). Nunca más de una. En la consola el MFA se exige siempre.
/// </summary>
public static class RestrictedTokenMarks
{
    public static async Task<(bool PasswordChangeOnly, bool MfaEnrollmentOnly, bool AttestationOnly)> ResolveAsync(
        User user,
        SessionSurface surface,
        IMfaRepository mfa,
        bool mfaEnforced,
        IOperatorAttestationRequirement attestation,
        CancellationToken ct
    )
    {
        var passwordChangeOnly = PasswordChangeRequirement.Applies(user, surface);
        var mfaEnrollmentOnly =
            !passwordChangeOnly
            && (surface is SessionSurface.Workspace or SessionSurface.PlatformConsole || surface.IsApp())
            && (await MfaRequirement.DisposeAsync(user, mfa, ct, ConsoleMfa.Enforced(surface, mfaEnforced))).MustEnroll;
        var attestationOnly = !passwordChangeOnly && !mfaEnrollmentOnly && await attestation.MustSignAsync(user, ct);
        return (passwordChangeOnly, mfaEnrollmentOnly, attestationOnly);
    }

    /// <summary>
    /// Cuarta marca, la última de la regla (V2-F5-L12): con la bandera encendida, todo token de una oficina inactiva
    /// sale de solo exportación. Solo llega aquí el TenantAdmin dentro de la ventana (lo filtran el login y la
    /// renovación); si otro camino llegara, el token igual quedaría acotado.
    /// </summary>
    public static async Task<bool> ExportOnlyAsync(
        User user,
        bool otherMark,
        ITenantRegistry tenants,
        ClosedTenantExportWindow window,
        CancellationToken ct
    ) => !otherMark && window.Enabled && await tenants.GetByIdAsync(user.TenantId, ct) is { IsActive: false };

    /// <summary>
    /// Oficina bloqueada por no pagar: el token de su TenantAdmin sale limitado a pagar, pedir la exportación y salir
    /// (CRM web y app del CRM). La sesión de Account, donde se paga, no se limita.
    /// </summary>
    public static async Task<bool> BlockedOfficeAsync(
        User user,
        SessionSurface surface,
        bool otherMark,
        ITenantRegistry tenants,
        CancellationToken ct
    ) =>
        !otherMark
        && surface is (SessionSurface.Workspace or SessionSurface.CrmMobile)
        && user.ActorType == UserActorType.TenantAdmin
        && await tenants.GetByIdAsync(user.TenantId, ct) is { IsActive: true, BillingAccessBlocked: true };

    /// <summary>¿TaxOffix liberó la exportación de la oficina cerrada y sigue vigente?</summary>
    public static async Task<bool> ExportReleasedAsync(
        User user,
        bool exportOnly,
        ITenantRegistry tenants,
        CancellationToken ct
    ) =>
        exportOnly
        && user.ActorType == UserActorType.TenantAdmin
        && (await tenants.GetByIdAsync(user.TenantId, ct))?.IsExportReleased(DateTime.UtcNow) == true;

    /// <summary>
    /// CP-03 (D-12 y D-78): mientras la oficina está bloqueada por impago o por prueba vencida (su plazo de cierre) y
    /// con la exportación liberada por TaxOffix, el token de su TenantAdmin suma la marca que le abre las descargas.
    /// Misma bandera que la exportación de la oficina cerrada.
    /// </summary>
    public static async Task<bool> BlockedOfficeExportAsync(
        User user,
        SessionSurface surface,
        bool otherMark,
        ITenantRegistry tenants,
        ClosedTenantExportWindow window,
        CancellationToken ct
    ) =>
        !otherMark
        && window.Enabled
        && surface == SessionSurface.Workspace
        && user.ActorType == UserActorType.TenantAdmin
        && await tenants.GetByIdAsync(user.TenantId, ct) is { IsActive: true, BillingAccessBlocked: true } tenant
        && tenant.IsExportReleased(DateTime.UtcNow);
}
