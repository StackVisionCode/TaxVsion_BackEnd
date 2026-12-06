using BuildingBlocks.Authorization;
using BuildingBlocks.Tenancy;
using TaxVision.Auth.Domain.Platform;

namespace TaxVision.Auth.Tests.Domain;

/// <summary>
/// V2-F3-L02 (DV2-05): concesión de emergencia de dos personas. Aprueba otra persona con el permiso, dura de 1 a 4
/// horas, una vencida no se aprueba y solo da la contención mientras está activa y para esa oficina.
/// </summary>
public sealed class EmergencyAccessGrantTests
{
    internal static readonly DateTime Now = new(2026, 12, 3, 15, 0, 0, DateTimeKind.Utc);
    internal static readonly Guid Requester = Guid.Parse("7a1d2e3f-4b5c-4d6e-8f90-a1b2c3d4e501");
    internal static readonly Guid Approver = Guid.Parse("7a1d2e3f-4b5c-4d6e-8f90-a1b2c3d4e502");
    internal static readonly Guid Office = Guid.Parse("30000000-0000-0000-0000-0000000000c3");
    internal static readonly Guid Incident = Guid.Parse("40000000-0000-0000-0000-0000000000c3");
    internal const string Reason = "Contain the compromised office sessions now.";

    [Fact]
    public void Approver_must_differ_from_requester()
    {
        var grant = Requested();

        var self = grant.Approve(Requester, approverMayApprove: true, Now.AddMinutes(5));

        Assert.Equal(EmergencyGrantErrors.SelfApproval, self.Error);
        Assert.Equal(EmergencyAccessGrantStatus.Requested, grant.Status);

        var withoutPermission = grant.Approve(Approver, approverMayApprove: false, Now.AddMinutes(5));
        Assert.Equal(EmergencyGrantErrors.ApproverNotAllowed, withoutPermission.Error);

        Assert.True(grant.Approve(Approver, approverMayApprove: true, Now.AddMinutes(5)).IsSuccess);
        Assert.Equal(EmergencyAccessGrantStatus.Active, grant.Status);
        Assert.Equal(Approver, grant.ApproverUserId);
        Assert.Equal(Now.AddMinutes(5).AddMinutes(90), grant.ExpiresAtUtc);
    }

    [Theory]
    [InlineData(59)]
    [InlineData(241)]
    [InlineData(0)]
    public void Duration_is_capped_at_four_hours(int minutes)
    {
        var result = Request(minutes);

        Assert.Equal(EmergencyGrantErrors.InvalidDuration, result.Error);
    }

    [Theory]
    [InlineData(60)]
    [InlineData(240)]
    public void Duration_between_one_and_four_hours_is_accepted(int minutes)
    {
        Assert.True(Request(minutes).IsSuccess);
    }

    [Fact]
    public void Expired_grant_cannot_be_approved()
    {
        var grant = Requested();

        var late = grant.Approve(Approver, true, Now.Add(EmergencyAccessGrant.ApprovalWindow));

        Assert.Equal(EmergencyGrantErrors.Expired, late.Error);
        Assert.True(grant.Expire(Now.Add(EmergencyAccessGrant.ApprovalWindow)).IsSuccess);
        Assert.Equal(EmergencyAccessGrantStatus.Expired, grant.Status);
        Assert.Equal(EmergencyGrantErrors.Expired, grant.Approve(Approver, true, Now.AddMinutes(1)).Error);
    }

    [Fact]
    public void Only_a_customer_office_can_be_targeted()
    {
        Assert.Equal(EmergencyGrantErrors.OfficeNotCustomer, Request(90, TenantKind.Platform).Error);
        Assert.Equal(EmergencyGrantErrors.OfficeNotFound, Request(90, null).Error);
        var platform = EmergencyAccessGrant.Request(
            Requester,
            PlatformTenant.Id,
            TenantKind.Customer,
            Incident,
            EmergencyAccessCapability.IncidentContainment,
            90,
            Reason,
            null,
            Now
        );
        Assert.Equal(EmergencyGrantErrors.OfficeNotCustomer, platform.Error);
    }

    [Fact]
    public void Active_grant_gives_only_incident_containment_until_it_expires()
    {
        var grant = Active();

        Assert.Equal([PlatformPermissions.SecurityIncidentContain], grant.PermissionCodes);
        Assert.True(grant.IsActiveAt(Now.AddMinutes(30)));
        Assert.False(grant.IsActiveAt(Now.AddMinutes(95)));
        Assert.Equal(EmergencyGrantErrors.NotDue, grant.Expire(Now.AddMinutes(30)).Error);
        Assert.True(grant.Expire(Now.AddMinutes(95)).IsSuccess);
        Assert.Equal(EmergencyAccessGrantStatus.Expired, grant.Status);
        Assert.False(grant.IsActiveAt(Now.AddMinutes(30)));
    }

    [Fact]
    public void Requester_releases_and_someone_else_revokes()
    {
        var released = Active();
        Assert.Equal(EmergencyGrantErrors.NotRequester, released.Release(Approver, Reason, Now.AddMinutes(10)).Error);
        Assert.True(released.Release(Requester, Reason, Now.AddMinutes(10)).IsSuccess);
        Assert.Equal(EmergencyAccessGrantStatus.Released, released.Status);
        Assert.Equal(Requester, released.EndedByUserId);

        var revoked = Active();
        Assert.Equal(EmergencyGrantErrors.SelfRevocation, revoked.Revoke(Requester, true, Reason, Now).Error);
        Assert.Equal(EmergencyGrantErrors.ApproverNotAllowed, revoked.Revoke(Approver, false, Reason, Now).Error);
        Assert.True(revoked.Revoke(Approver, true, Reason, Now.AddMinutes(10)).IsSuccess);
        Assert.Equal(EmergencyAccessGrantStatus.Revoked, revoked.Status);
        Assert.Equal(Approver, revoked.EndedByUserId);
        Assert.Equal(EmergencyGrantErrors.NotActive, revoked.Release(Requester, Reason, Now.AddMinutes(11)).Error);
    }

    [Fact]
    public void Rejected_request_never_activates()
    {
        var grant = Requested();

        Assert.Equal(EmergencyGrantErrors.SelfApproval, grant.Reject(Requester, true, Reason, Now).Error);
        Assert.True(grant.Reject(Approver, true, Reason, Now.AddMinutes(2)).IsSuccess);

        Assert.Equal(EmergencyAccessGrantStatus.Rejected, grant.Status);
        Assert.Equal(EmergencyGrantErrors.NotPending, grant.Approve(Approver, true, Now.AddMinutes(3)).Error);
        Assert.False(grant.IsActiveAt(Now.AddMinutes(3)));
    }

    internal static BuildingBlocks.Results.Result<EmergencyAccessGrant> Request(
        int minutes,
        TenantKind? kind = TenantKind.Customer,
        Guid? requester = null,
        DateTime? now = null
    ) =>
        EmergencyAccessGrant.Request(
            requester ?? Requester,
            Office,
            kind,
            Incident,
            EmergencyAccessCapability.IncidentContainment,
            minutes,
            Reason,
            "SEC-42",
            now ?? Now
        );

    internal static EmergencyAccessGrant Requested(Guid? requester = null, DateTime? now = null) =>
        Request(90, requester: requester, now: now).Value;

    internal static EmergencyAccessGrant Active(Guid? requester = null, DateTime? now = null)
    {
        var at = now ?? Now;
        var grant = Requested(requester, at);
        Assert.True(grant.Approve(Approver, true, at).IsSuccess);
        return grant;
    }
}
