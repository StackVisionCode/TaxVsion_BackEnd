using BuildingBlocks.Results;

namespace TaxVision.Auth.Domain.Ownership;

/// <summary>Reglas del cambio de dueño de una oficina (D-32).</summary>
public static class OwnershipErrors
{
    public static readonly Error NotFound = new("Ownership.NotFound", "The ownership transfer was not found.");

    public static readonly Error NotOwner = new(
        "Ownership.NotOwner",
        "Only the account owner can transfer the ownership of the office."
    );

    public static readonly Error TargetNotAdmin = new(
        "Ownership.TargetNotAdmin",
        "The new owner must be another active administrator of this office."
    );

    public static readonly Error NotRecipient = new(
        "Ownership.NotRecipient",
        "Only the administrator the transfer was sent to can accept or decline it."
    );

    public static readonly Error MfaRequired = new(
        "Ownership.MfaRequired",
        "Turn on two-step verification before you accept the ownership of the office."
    );

    public static readonly Error Expired = new("Ownership.Expired", "This ownership transfer expired.");

    public static readonly Error NotPending = new(
        "Ownership.NotPending",
        "This ownership transfer is no longer waiting for an answer."
    );

    public static readonly Error NotPreviousOwner = new(
        "Ownership.NotPreviousOwner",
        "Only the previous owner can undo this transfer."
    );

    public static readonly Error RevertWindowClosed = new(
        "Ownership.RevertWindowClosed",
        "The time to undo this transfer is over."
    );

    public static readonly Error AlreadyOpen = new(
        "Ownership.AlreadyOpen",
        "There is already an ownership change in progress for this office."
    );

    public static readonly Error NotDue = new("Ownership.NotDue", "This ownership transfer has not expired yet.");

    public static readonly Error OwnerChanged = new(
        "Ownership.OwnerChanged",
        "The owner of the office changed since this transfer was made."
    );
}
