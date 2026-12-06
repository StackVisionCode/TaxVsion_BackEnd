namespace BuildingBlocks.ActorTypeAuthorization;

/// <summary>
/// Token que Auth emite al operador de plataforma mientras no firme el aviso de confidencialidad vigente (DV2-22).
/// Lleva su propia audiencia y una marca: solo lee el aviso, lo firma o cierra sesión. Pieza aditiva: los servicios
/// que no la conocen lo rechazan solos por la audiencia.
/// </summary>
public static class OperatorAttestationToken
{
    public const string Audience = "TaxVision.OperatorAttestation";
    public const string ClaimType = "op_attest";
    public const string Required = "required";

    /// <summary>Código del 403 cuando el token «solo aviso» intenta usar otra cosa.</summary>
    public const string ErrorCode = "Attestation.Required";

    /// <summary>Lo único que se puede hacer con este token (además de los endpoints anónimos de login y refresh).</summary>
    public static readonly IReadOnlyList<(string Method, string Path)> AllowedRoutes =
    [
        ("GET", "/auth/platform/attestations/current"),
        ("POST", "/auth/platform/attestations/current/sign"),
        ("POST", "/auth/logout"),
    ];

    public static bool IsRequired(System.Security.Claims.ClaimsPrincipal user) =>
        user.HasClaim(claim => claim.Type == ClaimType && claim.Value == Required);

    public static bool IsAllowed(string method, string path) =>
        AllowedRoutes.Any(route =>
            string.Equals(route.Method, method, StringComparison.OrdinalIgnoreCase)
            && string.Equals(route.Path, path.TrimEnd('/'), StringComparison.OrdinalIgnoreCase)
        );
}
