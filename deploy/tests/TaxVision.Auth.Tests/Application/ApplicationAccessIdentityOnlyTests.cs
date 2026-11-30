using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Domain.Mfa;
using TaxVision.Auth.Domain.RefreshTokens;
using TaxVision.Auth.Domain.Tenants;
using TaxVision.Auth.Domain.Users;

namespace TaxVision.Auth.Tests.Application;

/// <summary>
/// APP-016: con app y sin portal, el portal solo abre el token restringido (alta de MFA o cambio obligatorio);
/// una sesión normal del portal recibe el código de negocio con la app como alternativa.
/// </summary>
public sealed class ApplicationAccessIdentityOnlyTests
{
    private static readonly DateTime Now = new(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Without_portal_but_with_the_app_the_portal_is_identity_only()
    {
        var access = TenantApplicationAccess.Inherited with { ClientPortal = false };

        var decision = ApplicationAccessPolicy.Evaluate(ClientApplication.ClientPortal, access, Now);

        Assert.Equal(ApplicationAccessVerdict.IdentityOnly, decision.Verdict);
        Assert.Equal(ClientApplication.ClientMobile, decision.Alternative);
    }

    [Fact]
    public void Without_portal_nor_app_there_is_nothing_to_prepare()
    {
        var access = TenantApplicationAccess.Inherited with { ClientPortal = false, ClientMobile = false };

        var decision = ApplicationAccessPolicy.Evaluate(ClientApplication.ClientPortal, access, Now);

        Assert.Equal(ApplicationAccessVerdict.NotIncluded, decision.Verdict);
        Assert.Null(decision.Alternative);
    }

    [Fact]
    public void The_app_without_right_offers_the_portal_as_alternative()
    {
        var access = TenantApplicationAccess.Inherited with { ClientMobile = false };

        var decision = ApplicationAccessPolicy.Evaluate(ClientApplication.ClientMobile, access, Now);

        Assert.Equal(ApplicationAccessVerdict.NotIncluded, decision.Verdict);
        Assert.Equal(ClientApplication.ClientPortal, decision.Alternative);
    }

    [Fact]
    public async Task A_pending_mfa_enrollment_gets_the_restricted_portal_session()
    {
        var (gate, user, _) = Arrange();

        Assert.Null(await gate.CheckAsync(user, SessionSurface.Workspace, "login", CancellationToken.None));
    }

    [Fact]
    public async Task Once_enrolled_the_portal_gets_the_business_code_with_the_app_as_alternative()
    {
        var (gate, user, mfa) = Arrange();
        mfa.Enroll(user);

        var error = await gate.CheckAsync(user, SessionSurface.Workspace, "refresh", CancellationToken.None);

        Assert.NotNull(error);
        Assert.Equal("Auth.ApplicationAccessNotIncluded", error.Code);
        Assert.Equal("client_portal", error.Params!["application"]);
        Assert.Equal("client_mobile", error.Params["alternativeApplication"]);
    }

    private static (ApplicationAccessGate Gate, User User, InMemoryMfaRepository Mfa) Arrange()
    {
        var tenantId = Guid.NewGuid();
        var user = User.Register(
            tenantId,
            "Cleo",
            "Client",
            "cleo@example.com",
            "hash",
            UserActorType.CustomerPortal,
            Guid.NewGuid()
        ).Value;
        var limits = new InMemoryPlanLimitsStore();
        limits.Set(tenantId, clientPortal: false);
        var mfa = new InMemoryMfaRepository { Policy = TenantMfaPolicy.CreateDefault(tenantId) };
        mfa.Policy.Update(requireForEmployees: false, requireForCustomerPortal: true, trustedDeviceDays: 30);
        return (ApplicationAccessTestKit.Gate(limits, mfa: mfa, mfaEnforced: true), user, mfa);
    }
}
