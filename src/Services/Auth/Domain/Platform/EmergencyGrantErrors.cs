using BuildingBlocks.Results;

namespace TaxVision.Auth.Domain.Platform;

public static class EmergencyGrantErrors
{
    public static readonly Error NotFound = new("EmergencyGrant.NotFound", "The emergency access grant was not found.");
    public static readonly Error ActorRequired = new("EmergencyGrant.ActorRequired", "The operator is required.");
    public static readonly Error RequesterNotAllowed = new(
        "EmergencyGrant.RequesterNotAllowed",
        "Only an active platform operator with two-step verification can request emergency access."
    );
    public static readonly Error SelfApproval = new(
        "EmergencyGrant.SelfApproval",
        "Another operator must approve or reject your emergency access request."
    );
    public static readonly Error ApproverNotAllowed = new(
        "EmergencyGrant.ApproverNotAllowed",
        "Only an operator who can approve emergency access can do this."
    );
    public static readonly Error OfficeNotFound = new("EmergencyGrant.OfficeNotFound", "The office does not exist.");
    public static readonly Error OfficeNotCustomer = new(
        "EmergencyGrant.OfficeNotCustomer",
        "Emergency access can only target a customer office."
    );
    public static readonly Error InvalidDuration = new(
        "EmergencyGrant.InvalidDuration",
        $"The duration must be between {EmergencyAccessGrant.MinDurationMinutes} and {EmergencyAccessGrant.MaxDurationMinutes} minutes."
    );
    public static readonly Error InvalidCapability = new(
        "EmergencyGrant.InvalidCapability",
        "The requested capability is not valid."
    );
    public static readonly Error InvalidTicket = new(
        "EmergencyGrant.InvalidTicket",
        $"The ticket can have at most {EmergencyAccessGrant.MaxTicketLength} characters."
    );
    public static readonly Error IncidentNotOpen = new(
        "EmergencyGrant.IncidentNotOpen",
        "Emergency access needs a security incident that is still open."
    );
    public static readonly Error OfficeNotInIncident = new(
        "EmergencyGrant.OfficeNotInIncident",
        "The office is not one of the offices affected by the incident."
    );
    public static readonly Error AlreadyOpen = new(
        "EmergencyGrant.AlreadyOpen",
        "You already have a pending or active emergency access grant for this office."
    );
    public static readonly Error NotPending = new(
        "EmergencyGrant.NotPending",
        "Only a pending request can be approved or rejected."
    );
    public static readonly Error Expired = new(
        "EmergencyGrant.Expired",
        "The request expired before it was approved. Ask again."
    );
    public static readonly Error NotActive = new("EmergencyGrant.NotActive", "The emergency access is not active.");
    public static readonly Error SelfRevocation = new(
        "EmergencyGrant.SelfRevocation",
        "Release your own emergency access instead of revoking it."
    );
    public static readonly Error NotRequester = new(
        "EmergencyGrant.NotRequester",
        "Only the operator who requested the emergency access can release it."
    );
    public static readonly Error NotDue = new("EmergencyGrant.NotDue", "The emergency access has not expired yet.");

    /// <summary>Sin concesión activa propia para esa oficina (ABAC por oficina, V2-F3-L03).</summary>
    public static readonly Error ScopeMismatch = new(
        "EmergencyGrant.ScopeMismatch",
        "You need an active emergency access grant for this office."
    );
}
