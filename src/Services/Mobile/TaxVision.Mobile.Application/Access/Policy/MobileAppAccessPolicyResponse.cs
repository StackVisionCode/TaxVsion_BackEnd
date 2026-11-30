using TaxVision.Mobile.Domain.Access;

namespace TaxVision.Mobile.Application.Access.Policy;

/// <summary><c>GET /mobile/platform/application-access-policy</c>. Sin cambios guardados, las fechas van vacías.</summary>
public sealed record MobileAppAccessPolicyResponse(string Mode, DateTime? UpdatedAtUtc, Guid? UpdatedBy)
{
    public static MobileAppAccessPolicyResponse From(MobileAppAccessPolicy policy, bool stored) =>
        new(policy.Mode.ToString(), stored ? policy.UpdatedAtUtc : null, stored ? policy.UpdatedBy : null);
}
