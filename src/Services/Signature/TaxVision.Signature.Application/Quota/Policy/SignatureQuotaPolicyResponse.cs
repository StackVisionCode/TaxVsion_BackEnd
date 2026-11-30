using TaxVision.Signature.Domain.Quota;

namespace TaxVision.Signature.Application.Quota.Policy;

/// <summary><c>GET /signature/platform/quota-policy</c>. Sin cambios guardados, las fechas van vacías.</summary>
public sealed record SignatureQuotaPolicyResponse(string Mode, DateTime? UpdatedAtUtc, Guid? UpdatedBy)
{
    public static SignatureQuotaPolicyResponse From(SignatureQuotaPolicy policy, bool stored) =>
        new(policy.Mode.ToString(), stored ? policy.UpdatedAtUtc : null, stored ? policy.UpdatedBy : null);
}
