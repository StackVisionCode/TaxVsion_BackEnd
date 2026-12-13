using BuildingBlocks.Tenancy;
using TaxVision.Auth.Domain.Tenants;

namespace TaxVision.Auth.Tests.Domain;

/// <summary>CP-09 (D-91): plazo del cliente del portal para descargar lo suyo tras el cierre de la oficina.</summary>
public sealed class ClosedOfficePortalPolicyTests
{
    private static readonly DateTime Now = new(2026, 12, 11, 15, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void The_default_is_thirty_days()
    {
        var policy = ClosedOfficePortalPolicy.CreateDefault(Now);

        Assert.Equal(30, policy.DownloadDays);
        Assert.Equal(Now.AddDays(30), policy.WindowEndsAt(Now));
    }

    [Fact]
    public void An_operator_changes_the_days_with_a_reason()
    {
        var policy = ClosedOfficePortalPolicy.CreateDefault(Now);
        var actor = Guid.NewGuid();

        var changed = policy.Change(45, "Legal asked for more time", actor, Now.AddHours(1));

        Assert.True(changed.IsSuccess);
        Assert.Equal(45, policy.DownloadDays);
        Assert.Equal(actor, policy.UpdatedBy);
        Assert.Equal(Now.AddHours(1), policy.UpdatedAtUtc);
    }

    [Theory]
    [InlineData(ClosedOfficePortalPolicy.MinDownloadDays - 1)]
    [InlineData(ClosedOfficePortalPolicy.MaxDownloadDays + 1)]
    public void Days_out_of_range_are_rejected(int days)
    {
        var policy = ClosedOfficePortalPolicy.CreateDefault(Now);

        var changed = policy.Change(days, "reason", Guid.NewGuid(), Now);

        Assert.Equal("ClosedOfficePortalPolicy.OutOfRange", changed.Error.Code);
        Assert.Equal(30, policy.DownloadDays);
    }

    [Fact]
    public void A_reason_is_required()
    {
        var changed = ClosedOfficePortalPolicy.CreateDefault(Now).Change(20, " ", Guid.NewGuid(), Now);

        Assert.Equal("ClosedOfficePortalPolicy.ReasonRequired", changed.Error.Code);
    }

    [Fact]
    public void The_tenant_window_is_open_only_while_closed_and_before_its_end()
    {
        var tenant = Tenant.Register(Guid.NewGuid(), "Closed", "closed", TenantKind.Customer, "Etc/UTC").Value;
        tenant.SetPortalDownloadWindow(Now.AddDays(30));

        Assert.False(tenant.IsPortalDownloadWindowOpen(Now));

        tenant.SetActive(false);
        Assert.True(tenant.IsPortalDownloadWindowOpen(Now));
        Assert.False(tenant.IsPortalDownloadWindowOpen(Now.AddDays(30)));

        tenant.SetPortalDownloadWindow(null);
        Assert.False(tenant.IsPortalDownloadWindowOpen(Now));
    }
}
