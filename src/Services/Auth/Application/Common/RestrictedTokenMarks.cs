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
}
