using TaxVision.Auth.Domain.Ownership;
using TaxVision.Auth.Domain.Users;
using TaxVision.Auth.Domain.Users.Events;

namespace TaxVision.Auth.Tests.Domain;

/// <summary>
/// SP-16 (D-32): la oficina transfiere su dueño. Solo el dueño la inicia, la acepta un administrador con MFA, el dueño
/// anterior queda como administrador y puede revertirla dentro del plazo; si nadie la acepta, caduca.
/// </summary>
public sealed class OwnershipTransferTests
{
    private static readonly DateTime Now = new(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc);
    private static readonly TimeSpan AcceptWindow = TimeSpan.FromDays(7);
    private static readonly TimeSpan RevertWindow = TimeSpan.FromDays(7);

    private readonly Guid _tenant = Guid.NewGuid();

    [Fact]
    public void Only_the_owner_can_start_a_transfer()
    {
        var (_, admin) = Office();
        var other = Admin("Cora");

        var started = OwnershipTransfer.Start(admin, other, Now, AcceptWindow);

        Assert.Equal(OwnershipErrors.NotOwner.Code, started.Error.Code);
    }

    [Fact]
    public void The_new_owner_must_be_an_active_administrator_of_the_same_office()
    {
        var (owner, _) = Office();
        var employee = User.Register(
            _tenant,
            "Eli",
            "Staff",
            "eli@example.test",
            "hash",
            UserActorType.TenantEmployee
        ).Value;
        var foreign = User.Register(
            Guid.NewGuid(),
            "Fay",
            "Admin",
            "fay@example.test",
            "hash",
            UserActorType.TenantAdmin
        ).Value;

        Assert.Equal(
            OwnershipErrors.TargetNotAdmin.Code,
            OwnershipTransfer.Start(owner, employee, Now, AcceptWindow).Error.Code
        );
        Assert.Equal(
            OwnershipErrors.TargetNotAdmin.Code,
            OwnershipTransfer.Start(owner, foreign, Now, AcceptWindow).Error.Code
        );
        Assert.Equal(
            OwnershipErrors.TargetNotAdmin.Code,
            OwnershipTransfer.Start(owner, owner, Now, AcceptWindow).Error.Code
        );
    }

    [Fact]
    public void Accepting_needs_the_invited_administrator_with_mfa()
    {
        var (owner, admin) = Office();
        var transfer = OwnershipTransfer.Start(owner, admin, Now, AcceptWindow).Value;

        Assert.Equal(OwnershipErrors.NotRecipient.Code, transfer.Accept(owner, Now, RevertWindow).Error.Code);
        Assert.Equal(OwnershipErrors.MfaRequired.Code, transfer.Accept(admin, Now, RevertWindow).Error.Code);

        admin.EnableMfa();
        Assert.True(transfer.Accept(admin, Now.AddHours(1), RevertWindow).IsSuccess);
        Assert.Equal(OwnershipTransferStatus.Accepted, transfer.Status);
        Assert.Equal(Now.AddHours(1) + RevertWindow, transfer.RevertibleUntilUtc);
    }

    [Fact]
    public void A_transfer_nobody_accepts_expires()
    {
        var (owner, admin) = Office();
        admin.EnableMfa();
        var transfer = OwnershipTransfer.Start(owner, admin, Now, AcceptWindow).Value;

        Assert.False(transfer.IsDueAt(Now.AddDays(6)));
        Assert.Equal(OwnershipErrors.Expired.Code, transfer.Accept(admin, Now.AddDays(7), RevertWindow).Error.Code);
        Assert.True(transfer.IsDueAt(Now.AddDays(7)));
        Assert.True(transfer.Expire(Now.AddDays(7)).IsSuccess);
        Assert.Equal(OwnershipTransferStatus.Expired, transfer.Status);
    }

    [Fact]
    public void Handing_over_moves_the_owner_seat_and_keeps_the_previous_owner_as_admin()
    {
        var (owner, admin) = Office();
        var adminSlot = admin.SlotPriorityAt;

        var handed = User.HandOverOwnership(owner, admin, owner.Id, "Ownership transfer");

        Assert.True(handed.IsSuccess);
        Assert.True(admin.IsOwner);
        Assert.False(owner.IsOwner);
        Assert.Equal(UserActorType.TenantAdmin, owner.ActorType);
        Assert.Equal(adminSlot, owner.SlotPriorityAt);
        Assert.Equal(2, admin.DomainEvents.Concat(owner.DomainEvents).OfType<UserSlotPriorityOverridden>().Count());
    }

    [Fact]
    public void Handing_over_fails_when_the_giver_is_not_the_owner()
    {
        var (_, admin) = Office();
        var other = Admin("Gus");

        Assert.Equal(
            OwnershipErrors.NotOwner.Code,
            User.HandOverOwnership(admin, other, admin.Id, "Ownership transfer").Error.Code
        );
    }

    [Fact]
    public void Only_the_previous_owner_reverts_and_only_within_the_window()
    {
        var (owner, admin) = Office();
        admin.EnableMfa();
        var transfer = OwnershipTransfer.Start(owner, admin, Now, AcceptWindow).Value;
        Assert.True(transfer.Accept(admin, Now, RevertWindow).IsSuccess);

        Assert.Equal(OwnershipErrors.NotPreviousOwner.Code, transfer.Revert(admin.Id, Now.AddDays(1)).Error.Code);
        Assert.Equal(OwnershipErrors.RevertWindowClosed.Code, transfer.Revert(owner.Id, Now.AddDays(8)).Error.Code);
        Assert.True(transfer.Revert(owner.Id, Now.AddDays(6)).IsSuccess);
        Assert.Equal(OwnershipTransferStatus.Reverted, transfer.Status);
    }

    [Fact]
    public void The_owner_cancels_and_the_recipient_declines_a_pending_transfer()
    {
        var (owner, admin) = Office();
        var first = OwnershipTransfer.Start(owner, admin, Now, AcceptWindow).Value;
        var second = OwnershipTransfer.Start(owner, admin, Now, AcceptWindow).Value;

        Assert.Equal(OwnershipErrors.NotOwner.Code, first.Cancel(admin.Id, Now).Error.Code);
        Assert.True(first.Cancel(owner.Id, Now).IsSuccess);
        Assert.Equal(OwnershipTransferStatus.Cancelled, first.Status);

        Assert.Equal(OwnershipErrors.NotRecipient.Code, second.Decline(owner.Id, Now).Error.Code);
        Assert.True(second.Decline(admin.Id, Now).IsSuccess);
        Assert.Equal(OwnershipTransferStatus.Declined, second.Status);
        Assert.Equal(OwnershipErrors.NotPending.Code, second.Cancel(owner.Id, Now).Error.Code);
    }

    private (User Owner, User Admin) Office()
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
        return (owner, Admin("Bea"));
    }

    private User Admin(string name) =>
        User.Register(_tenant, name, "Admin", $"{name}@example.test", "hash", UserActorType.TenantAdmin).Value;
}
