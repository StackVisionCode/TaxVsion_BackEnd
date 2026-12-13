using TaxVision.Auth.Domain.Mfa;
using TaxVision.Auth.Domain.Users;

namespace TaxVision.Auth.Tests.Domain;

/// <summary>
/// Fase A1 — confirma que la política MFA por tenant distingue correctamente al
/// Tenant Customer (portal) del resto de actores. D-09: dueño y administradores deciden si la
/// activan; empleados y portal, a elección de la oficina.
/// </summary>
public sealed class TenantMfaPolicyTests
{
    [Fact]
    public void Admins_never_require_mfa_whatever_the_policy_says()
    {
        var policy = TenantMfaPolicy.CreateDefault(Guid.NewGuid());
        policy.Update(requireForEmployees: true, requireForCustomerPortal: true, trustedDeviceDays: 10);

        Assert.False(policy.RequiresFor(UserActorType.TenantAdmin));
    }

    [Fact]
    public void Platform_operators_always_require_mfa_whatever_the_policy_says()
    {
        // Guardar la política de la oficina de plataforma la crea con los valores por defecto:
        // eso no puede dejar a los operadores sin segundo factor.
        var policy = TenantMfaPolicy.CreateDefault(Guid.NewGuid());
        policy.Update(requireForEmployees: false, requireForCustomerPortal: false, trustedDeviceDays: 30);

        Assert.True(policy.RequiresFor(UserActorType.PlatformAdmin));
    }

    [Fact]
    public void Customer_portal_does_not_require_mfa_by_default()
    {
        var policy = TenantMfaPolicy.CreateDefault(Guid.NewGuid());

        Assert.False(policy.RequiresFor(UserActorType.CustomerPortal));
    }

    [Fact]
    public void Tenant_can_opt_into_requiring_mfa_for_the_customer_portal()
    {
        var policy = TenantMfaPolicy.CreateDefault(Guid.NewGuid());

        var result = policy.Update(requireForEmployees: false, requireForCustomerPortal: true, trustedDeviceDays: 30);

        Assert.True(result.IsSuccess);
        Assert.True(policy.RequiresFor(UserActorType.CustomerPortal));
        Assert.False(policy.RequiresFor(UserActorType.TenantEmployee));
    }
}
