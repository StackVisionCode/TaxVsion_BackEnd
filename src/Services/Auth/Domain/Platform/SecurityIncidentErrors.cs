using BuildingBlocks.Results;

namespace TaxVision.Auth.Domain.Platform;

public static class SecurityIncidentErrors
{
    public static readonly Error NotFound = new("Incident.NotFound", "The security incident was not found.");
    public static readonly Error InvalidTitle = new(
        "Incident.InvalidTitle",
        $"The title must have {SecurityIncident.MinTitleLength} to {SecurityIncident.MaxTitleLength} characters."
    );
    public static readonly Error DiscoveredInFuture = new(
        "Incident.DiscoveredInFuture",
        "The discovery date can't be in the future."
    );
    public static readonly Error InvalidSeverity = new("Incident.InvalidSeverity", "The severity is not valid.");
    public static readonly Error InvalidEncryption = new(
        "Incident.InvalidEncryption",
        "The data encryption value is not valid."
    );
    public static readonly Error ActorRequired = new("Incident.ActorRequired", "The operator is required.");
    public static readonly Error OfficeNotFound = new("Incident.OfficeNotFound", "An affected office does not exist.");
    public static readonly Error OfficeNotCustomer = new(
        "Incident.OfficeNotCustomer",
        "Only customer offices can be affected offices."
    );
    public static readonly Error DuplicateOffice = new(
        "Incident.DuplicateOffice",
        "Each affected office can appear only once."
    );
    public static readonly Error TooManyOffices = new(
        "Incident.TooManyOffices",
        $"An incident can list at most {SecurityIncident.MaxOffices} offices."
    );
    public static readonly Error InvalidState = new(
        "Incident.InvalidState",
        "Affected people must be counted by a valid two-letter US state code."
    );
    public static readonly Error InvalidCount = new(
        "Incident.InvalidCount",
        $"Each count must be between 0 and {AffectedCountByState.MaxCount:N0}."
    );
    public static readonly Error InvalidNoNoticeReason = new(
        "Incident.InvalidNoNoticeReason",
        "A reason for not notifying an office must have 10 to 500 characters."
    );
    public static readonly Error NotifiedOfficeCannotBeRemoved = new(
        "Incident.NotifiedOfficeCannotBeRemoved",
        "An office that was already notified can't be removed from the incident."
    );
    public static readonly Error InvalidTransition = new(
        "Incident.InvalidTransition",
        "The incident can only move Open → Contained → Notifying → Closed."
    );
    public static readonly Error OfficesRequired = new(
        "Incident.OfficesRequired",
        "Add at least one affected office before notifying."
    );
    public static readonly Error NotNotifying = new(
        "Incident.NotNotifying",
        "Office notices can only be requested while the incident is Notifying."
    );
    public static readonly Error NoOfficesPending = new(
        "Incident.NoOfficesPending",
        "Every affected office was already notified or has a reason not to be."
    );
    public static readonly Error InvalidNoticeKind = new("Incident.InvalidNoticeKind", "The notice kind is not valid.");
    public static readonly Error InvalidNoticeDate = new(
        "Incident.InvalidNoticeDate",
        "The notice date can't be in the future."
    );
    public static readonly Error InvalidReference = new(
        "Incident.InvalidReference",
        $"The reference can have at most {SecurityIncidentNotice.MaxReferenceLength} characters."
    );
    public static readonly Error OfficeNotInScope = new(
        "Incident.OfficeNotInScope",
        "An office notice must name one of the affected offices; other notices can't name an office."
    );
    public static readonly Error InvalidSummary = new(
        "Incident.InvalidSummary",
        $"The closing summary must have {SecurityIncident.MinSummaryLength} to {SecurityIncident.MaxSummaryLength:N0} characters."
    );
    public static readonly Error OfficesPending = new(
        "Incident.OfficesPending",
        "Every affected office needs a requested notice or a reason not to be notified before closing."
    );
    public static readonly Error Closed = new("Incident.Closed", "A closed incident can't change.");
}
