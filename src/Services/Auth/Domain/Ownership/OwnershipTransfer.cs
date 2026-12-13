using BuildingBlocks.Domain;
using BuildingBlocks.Results;
using TaxVision.Auth.Domain.Users;

namespace TaxVision.Auth.Domain.Ownership;

/// <summary>Pending → Accepted → Reverted; Pending → Declined | Cancelled | Expired.</summary>
public enum OwnershipTransferStatus
{
    Pending,
    Accepted,
    Declined,
    Cancelled,
    Expired,
    Reverted,
}

/// <summary>
/// Transferencia de dueño hecha por la oficina (D-32, SP-16). La inicia el dueño, la acepta otro administrador con MFA
/// y caduca si nadie la acepta. Aceptada, el dueño anterior puede revertirla dentro del plazo. El cambio de asiento lo
/// hace <see cref="User.HandOverOwnership"/>; aquí solo vive el estado del pedido.
/// </summary>
public sealed class OwnershipTransfer : AggregateRoot
{
    private OwnershipTransfer() { }

    [UserReference(UserReferenceKind.Provenance, Note = "Dueño que inició la transferencia; evidencia.")]
    public Guid FromUserId { get; private set; }

    [UserReference(UserReferenceKind.Provenance, Note = "Administrador que recibe la oficina; evidencia.")]
    public Guid ToUserId { get; private set; }

    public OwnershipTransferStatus Status { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime ExpiresAtUtc { get; private set; }
    public DateTime? AcceptedAtUtc { get; private set; }
    public DateTime? RevertibleUntilUtc { get; private set; }
    public DateTime? ClosedAtUtc { get; private set; }

    public static Result<OwnershipTransfer> Start(User owner, User newOwner, DateTime now, TimeSpan acceptWindow)
    {
        if (!owner.IsOwner || !owner.IsActive)
            return Result.Failure<OwnershipTransfer>(OwnershipErrors.NotOwner);
        if (!IsOtherActiveAdmin(owner, newOwner))
            return Result.Failure<OwnershipTransfer>(OwnershipErrors.TargetNotAdmin);

        var transfer = new OwnershipTransfer
        {
            FromUserId = owner.Id,
            ToUserId = newOwner.Id,
            Status = OwnershipTransferStatus.Pending,
            CreatedAtUtc = now,
            ExpiresAtUtc = now + acceptWindow,
        };
        transfer.SetTenant(owner.TenantId);
        return Result.Success(transfer);
    }

    /// <summary>Solo el administrador invitado, con MFA, antes de que caduque.</summary>
    public Result Accept(User acceptor, DateTime now, TimeSpan revertWindow)
    {
        if (Status != OwnershipTransferStatus.Pending)
            return Result.Failure(OwnershipErrors.NotPending);
        if (acceptor.Id != ToUserId)
            return Result.Failure(OwnershipErrors.NotRecipient);
        if (now >= ExpiresAtUtc)
            return Result.Failure(OwnershipErrors.Expired);
        if (!acceptor.IsActive || acceptor.ActorType != UserActorType.TenantAdmin)
            return Result.Failure(OwnershipErrors.TargetNotAdmin);
        if (!acceptor.MfaEnabled)
            return Result.Failure(OwnershipErrors.MfaRequired);

        Status = OwnershipTransferStatus.Accepted;
        AcceptedAtUtc = now;
        RevertibleUntilUtc = now + revertWindow;
        return Result.Success();
    }

    public Result Decline(Guid userId, DateTime now)
    {
        if (Status != OwnershipTransferStatus.Pending)
            return Result.Failure(OwnershipErrors.NotPending);
        if (userId != ToUserId)
            return Result.Failure(OwnershipErrors.NotRecipient);
        return Close(OwnershipTransferStatus.Declined, now);
    }

    public Result Cancel(Guid userId, DateTime now)
    {
        if (Status != OwnershipTransferStatus.Pending)
            return Result.Failure(OwnershipErrors.NotPending);
        if (userId != FromUserId)
            return Result.Failure(OwnershipErrors.NotOwner);
        return Close(OwnershipTransferStatus.Cancelled, now);
    }

    public bool IsDueAt(DateTime now) => Status == OwnershipTransferStatus.Pending && ExpiresAtUtc <= now;

    public Result Expire(DateTime now) =>
        IsDueAt(now) ? Close(OwnershipTransferStatus.Expired, now) : Result.Failure(OwnershipErrors.NotDue);

    public bool IsRevertibleAt(DateTime now) => Status == OwnershipTransferStatus.Accepted && RevertibleUntilUtc > now;

    /// <summary>El dueño anterior la deshace dentro del plazo.</summary>
    public Result Revert(Guid userId, DateTime now)
    {
        if (Status != OwnershipTransferStatus.Accepted)
            return Result.Failure(OwnershipErrors.NotPending);
        if (userId != FromUserId)
            return Result.Failure(OwnershipErrors.NotPreviousOwner);
        if (!IsRevertibleAt(now))
            return Result.Failure(OwnershipErrors.RevertWindowClosed);
        return Close(OwnershipTransferStatus.Reverted, now);
    }

    /// <summary>Pendiente o aceptada con el plazo de revertir abierto: bloquea otro cambio de dueño.</summary>
    public bool IsOpenAt(DateTime now) =>
        (Status == OwnershipTransferStatus.Pending && ExpiresAtUtc > now) || IsRevertibleAt(now);

    internal static bool IsOtherActiveAdmin(User owner, User candidate) =>
        candidate.Id != owner.Id
        && candidate.TenantId == owner.TenantId
        && candidate.IsActive
        && candidate.ActorType == UserActorType.TenantAdmin;

    private Result Close(OwnershipTransferStatus status, DateTime now)
    {
        Status = status;
        ClosedAtUtc = now;
        return Result.Success();
    }
}
