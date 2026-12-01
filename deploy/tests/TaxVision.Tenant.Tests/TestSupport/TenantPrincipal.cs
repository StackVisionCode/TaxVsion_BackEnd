using System.Security.Claims;

namespace TaxVision.Tenant.Tests.TestSupport;

/// <summary>Usuario de una oficina como lo arma el JWT (sub, tenant_id, actor_type).</summary>
internal static class TenantPrincipal
{
    public static ClaimsPrincipal For(Guid tenantId, Guid userId) =>
        new(
            new ClaimsIdentity(
                [
                    new Claim("sub", userId.ToString()),
                    new Claim("tenant_id", tenantId.ToString()),
                    new Claim("actor_type", "TenantAdmin"),
                ],
                "Bearer"
            )
        );
}
