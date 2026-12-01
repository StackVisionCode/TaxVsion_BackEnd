using TaxVision.Auth.Domain.ApplicationAccess;

namespace TaxVision.Auth.Application.ApplicationAccess.Policy;

/// <summary><c>GET /auth/admin/application-access-policy</c>. Sin cambios guardados, las fechas van vacías.</summary>
public sealed record ApplicationAccessPolicyResponse(
    string Mode,
    DateTime? UpdatedAtUtc,
    Guid? UpdatedBy,
    string PortalAccountLimitMode = "Enforce"
)
{
    public static ApplicationAccessPolicyResponse From(PlatformApplicationAccessPolicy policy, bool stored) =>
        new(
            policy.Mode.ToString(),
            stored ? policy.UpdatedAtUtc : null,
            stored ? policy.UpdatedBy : null,
            policy.PortalAccountLimitMode.ToString()
        );
}
