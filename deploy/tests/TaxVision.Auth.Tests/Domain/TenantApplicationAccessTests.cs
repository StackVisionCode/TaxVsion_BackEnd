using TaxVision.Auth.Domain.Tenants;

namespace TaxVision.Auth.Tests.Domain;

/// <summary>Estado de cada aplicación de la oficina a partir de la proyección: heredado, gracia y fuera de derecho.</summary>
public sealed class TenantApplicationAccessTests
{
    private static readonly DateTime Now = new(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Without_a_value_every_app_is_inherited_as_allowed()
    {
        var access = TenantApplicationAccess.Inherited;

        Assert.Equal(ApplicationAccessState.Allowed, access.Resolve(ClientApplication.ClientPortal, Now).State);
        Assert.Equal(ApplicationAccessState.Allowed, access.Resolve(ClientApplication.ClientMobile, Now).State);
        Assert.Equal(ApplicationAccessState.Allowed, access.Resolve(ClientApplication.CrmMobile, Now).State);
        Assert.True(TenantApplicationAccess.InheritedValue(ClientApplication.CrmMobile));
    }

    // La app del CRM queda encendida, pero un false explícito de Subscription se respeta.
    [Fact]
    public void An_explicit_false_closes_the_crm_app()
    {
        var access = TenantApplicationAccess.Inherited with { CrmMobile = false };

        Assert.Equal(ApplicationAccessState.NotIncluded, access.Resolve(ClientApplication.CrmMobile, Now).State);
    }

    [Fact]
    public void False_without_a_loss_date_is_not_included()
    {
        var access = TenantApplicationAccess.Inherited with { ClientMobile = false };

        Assert.Equal(ApplicationAccessState.NotIncluded, access.Resolve(ClientApplication.ClientMobile, Now).State);
    }

    [Fact]
    public void The_client_app_keeps_thirty_days_of_grace_from_the_loss_date()
    {
        var lostAt = Now.AddDays(-29);
        var access = TenantApplicationAccess.Inherited with { ClientMobile = false, ClientMobileLostAtUtc = lostAt };

        var status = access.Resolve(ClientApplication.ClientMobile, Now);

        Assert.Equal(ApplicationAccessState.Grace, status.State);
        Assert.Equal(lostAt.AddDays(30), status.GraceEndsAtUtc);
    }

    [Fact]
    public void After_thirty_days_the_client_app_is_not_included()
    {
        var access = TenantApplicationAccess.Inherited with
        {
            ClientMobile = false,
            ClientMobileLostAtUtc = Now.AddDays(-30),
        };

        Assert.Equal(ApplicationAccessState.NotIncluded, access.Resolve(ClientApplication.ClientMobile, Now).State);
    }

    [Fact]
    public void The_portal_never_has_grace()
    {
        var access = TenantApplicationAccess.Inherited with
        {
            ClientPortal = false,
            ClientPortalLostAtUtc = Now.AddMinutes(-1),
        };

        Assert.Equal(ApplicationAccessState.NotIncluded, access.Resolve(ClientApplication.ClientPortal, Now).State);
    }

    [Fact]
    public void Applications_without_a_commercial_key_are_always_allowed()
    {
        var access = TenantApplicationAccess.Inherited with { ClientPortal = false, ClientMobile = false };

        Assert.Equal(ApplicationAccessState.Allowed, access.Resolve(ClientApplication.CrmWeb, Now).State);
        Assert.Equal(ApplicationAccessState.Allowed, access.Resolve(ClientApplication.PlatformSupport, Now).State);
    }

    [Fact]
    public void Losing_an_app_dates_the_loss_and_regaining_it_clears_the_date()
    {
        var limits = TenantPlanLimits.Create(Guid.NewGuid(), "PRO", 10, 5, 0, "[]");

        var lost = limits.ApplyApplicationAccess(true, false, null, Now);
        Assert.Equal([ClientApplication.ClientMobile], lost);
        Assert.Equal(Now, limits.ClientMobileAccessLostAtUtc);

        limits.ApplyApplicationAccess(true, true, null, Now.AddDays(1));
        Assert.Null(limits.ClientMobileAccessLostAtUtc);
        Assert.True(limits.ClientMobileAccess);
    }

    [Fact]
    public void A_repeated_false_keeps_the_first_loss_date()
    {
        var limits = TenantPlanLimits.Create(Guid.NewGuid(), "PRO", 10, 5, 0, "[]");
        limits.ApplyApplicationAccess(false, null, null, Now);

        var lostAgain = limits.ApplyApplicationAccess(false, null, null, Now.AddDays(3));

        Assert.Empty(lostAgain);
        Assert.Equal(Now, limits.ClientPortalAccessLostAtUtc);
    }

    [Fact]
    public void From_inherited_to_false_also_dates_the_loss_and_opens_the_grace()
    {
        var limits = TenantPlanLimits.Create(Guid.NewGuid(), "PRO", 10, 5, 0, "[]");

        var lost = limits.ApplyApplicationAccess(true, false, null, Now);

        Assert.Equal([ClientApplication.ClientMobile], lost);
        Assert.Equal(Now, limits.ClientMobileAccessLostAtUtc);
        Assert.Equal(
            ApplicationAccessState.Grace,
            limits.ApplicationAccess.Resolve(ClientApplication.ClientMobile, Now.AddDays(1)).State
        );
    }

    // Oficina nueva (primera foto): nunca tuvo la app, así que no hay pérdida ni gracia.
    [Fact]
    public void A_new_office_without_the_app_is_not_included_and_gets_no_grace()
    {
        var limits = TenantPlanLimits.Create(Guid.NewGuid(), "STARTER", 1, 5, 0, "[]");

        var lost = limits.ApplyApplicationAccess(false, false, false, Now, firstSnapshot: true);

        Assert.Empty(lost);
        Assert.Null(limits.ClientMobileAccessLostAtUtc);
        Assert.Equal(
            ApplicationAccessState.NotIncluded,
            limits.ApplicationAccess.Resolve(ClientApplication.ClientMobile, Now.AddDays(1)).State
        );
    }
}
