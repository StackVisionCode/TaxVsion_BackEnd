using BuildingBlocks.Results;
using TaxVision.Auth.Domain.Ownership;
using TaxVision.Auth.Domain.Users.Events;

namespace TaxVision.Auth.Domain.Users;

/// <summary>Cambio de dueño (D-32).</summary>
public sealed partial class User
{
    /// <summary>
    /// Pasa el puesto del dueño a otro administrador de la oficina. El dueño anterior sigue como administrador y toma
    /// el asiento que tenía el nuevo dueño, así no cambia quién ocupa un asiento.
    /// </summary>
    public static Result HandOverOwnership(User currentOwner, User newOwner, Guid actorUserId, string reason)
    {
        if (!currentOwner.IsOwner)
            return Result.Failure(OwnershipErrors.NotOwner);
        if (!OwnershipTransfer.IsOtherActiveAdmin(currentOwner, newOwner))
            return Result.Failure(OwnershipErrors.TargetNotAdmin);

        var newOwnerSlot = newOwner.SlotPriorityAt ?? DateTime.UtcNow;
        currentOwner.MoveSlot(newOwnerSlot, actorUserId, reason);
        newOwner.MoveSlot(DateTime.MinValue, actorUserId, reason);
        return Result.Success();
    }

    private void MoveSlot(DateTime value, Guid actorUserId, string reason)
    {
        var previous = SlotPriorityAt;
        SlotPriorityAt = value;
        AddDomainEvent(new UserSlotPriorityOverridden(TenantId, Id, previous, value, actorUserId, reason.Trim()));
    }
}
