using BuildingBlocks.Tenancy;
using TaxVision.Auth.Application.Ownership;
using TaxVision.Auth.Domain.Ownership;
using TaxVision.Auth.Domain.Users;

namespace TaxVision.Auth.Tests.Domain;

/// <summary>
/// PC-18 y SP-16 (D-31, D-32 paso 3): soporte de TaxOffix registra el pedido con ticket y motivo; lo aplica otro
/// operador pasada la espera. El MFA solo se resetea al dueño sin otro administrador o a un operador.
/// </summary>
public sealed class IdentitySupportRequestTests
{
    private const string Ticket = "SUP-1042";
    private const string Reason = "Video call done, identity document matched the account.";

    private static readonly DateTime Now = new(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc);
    private static readonly TimeSpan MfaWait = TimeSpan.FromHours(24);
    private static readonly TimeSpan OwnerWait = TimeSpan.FromDays(7);

    private readonly Guid _tenant = Guid.NewGuid();
    private readonly Guid _operator = Guid.NewGuid();
    private readonly Guid _secondOperator = Guid.NewGuid();

    [Fact]
    public void Mfa_reset_is_for_an_office_owner()
    {
        var request = IdentitySupportRequest.ForMfaReset(_operator, Owner(), Ticket, Reason, Now, MfaWait);

        Assert.True(request.IsSuccess);
        Assert.Equal(Now + MfaWait, request.Value.EligibleAtUtc);
        Assert.Equal(IdentitySupportRequestStatus.Pending, request.Value.Status);
    }

    [Fact]
    public void Mfa_reset_of_an_employee_or_a_second_admin_is_done_by_the_office()
    {
        var employee = User.Register(
            _tenant,
            "Eli",
            "Staff",
            "eli@example.test",
            "hash",
            UserActorType.TenantEmployee
        ).Value;
        var admin = User.Register(_tenant, "Bea", "Admin", "bea@example.test", "hash", UserActorType.TenantAdmin).Value;

        Assert.Equal(
            IdentitySupportErrors.OfficeHandles.Code,
            IdentitySupportRequest.ForMfaReset(_operator, employee, Ticket, Reason, Now, MfaWait).Error.Code
        );
        Assert.Equal(
            IdentitySupportErrors.OfficeHandles.Code,
            IdentitySupportRequest.ForMfaReset(_operator, admin, Ticket, Reason, Now, MfaWait).Error.Code
        );
    }

    [Fact]
    public void Mfa_reset_covers_platform_operators_but_not_the_requester_himself()
    {
        var op = User.Register(
            PlatformTenant.Id,
            "Opal",
            "Ops",
            "opal@example.test",
            "hash",
            UserActorType.PlatformAdmin
        ).Value;

        Assert.True(IdentitySupportRequest.ForMfaReset(_operator, op, Ticket, Reason, Now, MfaWait).IsSuccess);
        Assert.Equal(
            IdentitySupportErrors.SelfTarget.Code,
            IdentitySupportRequest.ForMfaReset(op.Id, op, Ticket, Reason, Now, MfaWait).Error.Code
        );
    }

    [Fact]
    public void Ticket_and_reason_are_required()
    {
        var owner = Owner();

        Assert.Equal(
            IdentitySupportErrors.TicketRequired.Code,
            IdentitySupportRequest.ForMfaReset(_operator, owner, " ", Reason, Now, MfaWait).Error.Code
        );
        Assert.False(IdentitySupportRequest.ForMfaReset(_operator, owner, Ticket, "short", Now, MfaWait).IsSuccess);
    }

    [Fact]
    public void Another_operator_applies_and_only_after_the_wait()
    {
        var request = IdentitySupportRequest.ForMfaReset(_operator, Owner(), Ticket, Reason, Now, MfaWait).Value;

        Assert.Equal(IdentitySupportErrors.SameOperator.Code, request.Apply(_operator, Now.AddDays(2)).Error.Code);
        Assert.Equal(
            IdentitySupportErrors.WaitNotOver.Code,
            request.Apply(_secondOperator, Now.AddHours(23)).Error.Code
        );
        Assert.True(request.Apply(_secondOperator, Now.AddHours(24)).IsSuccess);
        Assert.Equal(IdentitySupportRequestStatus.Applied, request.Status);
        Assert.Equal(_secondOperator, request.ClosedByUserId);
        Assert.Equal(IdentitySupportErrors.NotPending.Code, request.Apply(_secondOperator, Now.AddDays(3)).Error.Code);
    }

    [Fact]
    public void A_pending_request_can_be_cancelled_and_then_never_applied()
    {
        var request = IdentitySupportRequest.ForMfaReset(_operator, Owner(), Ticket, Reason, Now, MfaWait).Value;

        Assert.True(request.Cancel(_operator, "Objection received by email from the owner.", Now).IsSuccess);
        Assert.Equal(IdentitySupportRequestStatus.Cancelled, request.Status);
        Assert.Equal(IdentitySupportErrors.NotPending.Code, request.Apply(_secondOperator, Now.AddDays(2)).Error.Code);
    }

    [Fact]
    public void Owner_change_needs_an_admin_with_mfa_and_waits_seven_days()
    {
        var owner = Owner();
        var admin = User.Register(_tenant, "Bea", "Admin", "bea@example.test", "hash", UserActorType.TenantAdmin).Value;

        Assert.Equal(
            IdentitySupportErrors.NewOwnerMfaRequired.Code,
            IdentitySupportRequest.ForOwnerChange(_operator, owner, admin, Ticket, Reason, Now, OwnerWait).Error.Code
        );

        admin.EnableMfa();
        var request = IdentitySupportRequest
            .ForOwnerChange(_operator, owner, admin, Ticket, Reason, Now, OwnerWait)
            .Value;
        Assert.Equal(IdentitySupportRequestKind.OwnerChange, request.Kind);
        Assert.Equal(owner.Id, request.TargetUserId);
        Assert.Equal(admin.Id, request.NewOwnerUserId);
        Assert.Equal(Now.AddDays(7), request.EligibleAtUtc);
        Assert.Equal(IdentitySupportErrors.WaitNotOver.Code, request.Apply(_secondOperator, Now.AddDays(6)).Error.Code);
    }

    [Fact]
    public void Owner_change_target_must_be_the_current_owner()
    {
        var notOwner = User.Register(
            _tenant,
            "Cora",
            "Admin",
            "cora@example.test",
            "hash",
            UserActorType.TenantAdmin
        ).Value;
        var admin = User.Register(_tenant, "Bea", "Admin", "bea@example.test", "hash", UserActorType.TenantAdmin).Value;
        admin.EnableMfa();

        Assert.Equal(
            OwnershipErrors.NotOwner.Code,
            IdentitySupportRequest.ForOwnerChange(_operator, notOwner, admin, Ticket, Reason, Now, OwnerWait).Error.Code
        );
    }

    [Fact]
    public void The_current_owner_rejects_a_support_owner_change()
    {
        var owner = Owner();
        var admin = User.Register(_tenant, "Bea", "Admin", "bea@example.test", "hash", UserActorType.TenantAdmin).Value;
        admin.EnableMfa();
        var request = IdentitySupportRequest
            .ForOwnerChange(_operator, owner, admin, Ticket, Reason, Now, OwnerWait)
            .Value;

        Assert.Equal(IdentitySupportErrors.NotCurrentOwner.Code, request.RejectByOwner(admin.Id, Now).Error.Code);
        Assert.True(request.RejectByOwner(owner.Id, Now.AddDays(1)).IsSuccess);
        Assert.Equal(IdentitySupportRequestStatus.Rejected, request.Status);
        Assert.Equal(IdentitySupportErrors.NotPending.Code, request.Apply(_secondOperator, Now.AddDays(8)).Error.Code);
    }

    [Fact]
    public void Waiting_periods_never_go_below_the_procedure()
    {
        var policy = IdentitySupportPolicy.CreateDefault(Now);

        Assert.Equal(24, policy.MfaResetWaitHours);
        Assert.Equal(7, policy.OwnerChangeWaitDays);
        Assert.Equal(7, policy.TransferAcceptDays);
        Assert.Equal(7, policy.TransferRevertDays);
        Assert.False(policy.Change(23, 7, 7, 7, "Shorter wait for a test.", _operator, Now).IsSuccess);
        Assert.False(policy.Change(24, 6, 7, 7, "Shorter wait for a test.", _operator, Now).IsSuccess);
        Assert.True(policy.Change(48, 10, 5, 3, "Longer waits after a review.", _operator, Now).IsSuccess);
        Assert.Equal(TimeSpan.FromHours(48), policy.MfaResetWait);
        Assert.Equal(TimeSpan.FromDays(3), policy.TransferRevertWindow);
    }

    [Fact]
    public void Waiting_periods_nobody_changed_have_no_change_date()
    {
        var policy = IdentitySupportPolicy.CreateDefault(Now);
        DateTime? untouched = IdentitySupportPolicyView.From(policy).UpdatedAtUtc;

        Assert.True(policy.Change(48, 10, 5, 3, "Longer waits after a review.", _operator, Now).IsSuccess);

        Assert.Null(untouched);
        Assert.Equal(Now, IdentitySupportPolicyView.From(policy).UpdatedAtUtc);
    }

    private User Owner()
    {
        var owner = User.Register(
            _tenant,
            "Ada",
            "Owner",
            "ada@example.test",
            "hash",
            UserActorType.TenantAdmin,
            onboardingId: Guid.NewGuid()
        ).Value;
        Assert.True(owner.IsOwner);
        return owner;
    }
}
