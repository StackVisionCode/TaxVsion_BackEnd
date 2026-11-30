using TaxVision.Auth.Domain.ApplicationAccess;
using TaxVision.Auth.Domain.Audit;
using TaxVision.Auth.Domain.RefreshTokens;
using TaxVision.Auth.Domain.Users;

namespace TaxVision.Auth.Tests.Application;

/// <summary>El interruptor (APP-PB): Measure deja pasar y deja rastro de lo que habría denegado; Off ni mira.</summary>
public sealed class ApplicationAccessMeasureModeTests
{
    [Fact]
    public async Task In_measure_the_client_gets_in_and_the_would_deny_is_audited()
    {
        var (user, limits) = ClientWithoutTheApp();
        var audit = new FakeAuthAuditWriter();
        var gate = ApplicationAccessTestKit.Gate(limits, ApplicationAccessMode.Measure, audit: audit);

        var error = await gate.CheckAsync(user, SessionSurface.Mobile, "mobile_sign_in", CancellationToken.None);

        Assert.Null(error);
        var log = Assert.Single(audit.Logs);
        Assert.Equal(AuthAuditAction.ApplicationAccessWouldDeny, log.Action);
        Assert.Equal(user.Id, log.UserId);
        Assert.Contains("client_mobile", log.DetailsJson);
        Assert.Contains("mobile_sign_in", log.DetailsJson);
    }

    [Fact]
    public async Task In_enforce_the_client_is_refused()
    {
        var (user, limits) = ClientWithoutTheApp();
        var audit = new FakeAuthAuditWriter();
        var gate = ApplicationAccessTestKit.Gate(limits, ApplicationAccessMode.Enforce, audit: audit);

        var error = await gate.CheckAsync(user, SessionSurface.Mobile, "mobile_sign_in", CancellationToken.None);

        Assert.Equal("Auth.ApplicationAccessNotIncluded", error!.Code);
        Assert.Equal("client_portal", error.Params!["alternativeApplication"]);
        Assert.Empty(audit.Logs);
    }

    [Fact]
    public async Task Off_does_not_look_at_the_projection()
    {
        var (user, limits) = ClientWithoutTheApp();
        var audit = new FakeAuthAuditWriter();
        var gate = ApplicationAccessTestKit.Gate(limits, ApplicationAccessMode.Off, audit: audit);

        Assert.Null(await gate.CheckAsync(user, SessionSurface.Mobile, "mobile_sign_in", CancellationToken.None));
        Assert.Empty(audit.Logs);
    }

    [Fact]
    public async Task Staff_in_the_crm_is_never_evaluated()
    {
        var tenantId = Guid.NewGuid();
        var limits = new InMemoryPlanLimitsStore();
        limits.Set(tenantId, clientPortal: false, clientMobile: false);
        var staff = User.Register(
            tenantId,
            "Sam",
            "Staff",
            "sam@example.com",
            "hash",
            UserActorType.TenantEmployee
        ).Value;

        var error = await ApplicationAccessTestKit
            .Gate(limits)
            .CheckAsync(staff, SessionSurface.Workspace, "login", CancellationToken.None);

        Assert.Null(error);
    }

    private static (User User, InMemoryPlanLimitsStore Limits) ClientWithoutTheApp()
    {
        var tenantId = Guid.NewGuid();
        var limits = new InMemoryPlanLimitsStore();
        limits.Set(tenantId, clientMobile: false, lostAtUtc: DateTime.UtcNow.AddDays(-40));
        var user = User.Register(
            tenantId,
            "Cleo",
            "Client",
            "cleo@example.com",
            "hash",
            UserActorType.CustomerPortal,
            Guid.NewGuid()
        ).Value;
        return (user, limits);
    }
}
