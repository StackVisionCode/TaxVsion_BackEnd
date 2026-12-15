using BuildingBlocks.Results;

namespace TaxVision.Auth.Domain.OfficeExports;

public static class OfficeExportErrors
{
    public static readonly Error NotFound = new("OfficeExport.NotFound", "The data export request was not found.");

    public static readonly Error NotAvailable = new(
        "OfficeExport.NotAvailable",
        "Only an administrator of a locked or closed office can request a data export."
    );

    public static readonly Error AlreadyPending = new(
        "OfficeExport.AlreadyPending",
        "This office already has a data export request waiting for an answer."
    );

    public static readonly Error AlreadyReleased = new(
        "OfficeExport.AlreadyReleased",
        "The data export of this office is already released."
    );

    public static readonly Error NotPending = new(
        "OfficeExport.NotPending",
        "This data export request was already answered."
    );

    public static readonly Error PurposeRequired = new(
        "OfficeExport.PurposeRequired",
        "Choose what you need the data for."
    );

    public static readonly Error NoteRequired = new("OfficeExport.NoteRequired", "Tell us what you need the data for.");

    public static readonly Error NoteTooLong = new(
        "OfficeExport.NoteTooLong",
        $"The note can have up to {OfficeExportRequest.MaxNoteLength} characters."
    );

    public static readonly Error DeclineReasonRequired = new(
        "OfficeExport.DeclineReasonRequired",
        "Choose one of the allowed reasons. Owing money is not one of them."
    );

    public static readonly Error DeclineNoteRequired = new(
        "OfficeExport.DeclineNoteRequired",
        "Write an internal note explaining the decision."
    );

    public static readonly Error OperatorNotAllowed = new(
        "OfficeExport.OperatorNotAllowed",
        "You need an active operator account with two-step verification and the right permission."
    );
}
