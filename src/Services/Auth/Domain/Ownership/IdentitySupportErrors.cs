using BuildingBlocks.Results;

namespace TaxVision.Auth.Domain.Ownership;

/// <summary>Reglas de las acciones de soporte de identidad (D-31, D-32 paso 3).</summary>
public static class IdentitySupportErrors
{
    public static readonly Error NotFound = new("IdentitySupport.NotFound", "The support request was not found.");

    public static readonly Error OfficeHandles = new(
        "IdentitySupport.OfficeHandles",
        "Only the office owner is reset by TaxOffix support. The owner resets everyone else from Team."
    );

    public static readonly Error TargetNotAllowed = new(
        "IdentitySupport.TargetNotAllowed",
        "Support can only reset two-step verification for an office owner or a TaxOffix operator."
    );

    public static readonly Error SelfTarget = new(
        "IdentitySupport.SelfTarget",
        "You cannot open a support request about your own account."
    );

    public static readonly Error TicketRequired = new(
        "IdentitySupport.TicketRequired",
        "A ticket number of up to 100 characters is required."
    );

    public static readonly Error SameOperator = new(
        "IdentitySupport.SameOperator",
        "Another operator must apply this request, not the one who registered it."
    );

    public static readonly Error WaitNotOver = new(
        "IdentitySupport.WaitNotOver",
        "The waiting period is not over yet."
    );

    public static readonly Error NotPending = new(
        "IdentitySupport.NotPending",
        "This support request is no longer pending."
    );

    public static readonly Error AlreadyPending = new(
        "IdentitySupport.AlreadyPending",
        "There is already a pending support request for this account."
    );

    public static readonly Error NewOwnerMfaRequired = new(
        "IdentitySupport.NewOwnerMfaRequired",
        "The new owner must be an administrator of the office with two-step verification turned on."
    );

    public static readonly Error NotCurrentOwner = new(
        "IdentitySupport.NotCurrentOwner",
        "Only the current owner of the office can reject this request."
    );

    public static readonly Error OperatorNotAllowed = new(
        "IdentitySupport.OperatorNotAllowed",
        "You need an active operator account with two-step verification and the right permission."
    );

    public static readonly Error UserNotFound = new("User.NotFound", "User was not found.");
}
