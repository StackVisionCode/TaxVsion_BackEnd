using BuildingBlocks.Results;

namespace TaxVision.Mobile.Domain.Trips;

/// <summary>Errores del catálogo de tasas del IRS.</summary>
public static class StandardMileageRateErrors
{
    public static readonly Error NotFound = new("StandardMileageRate.NotFound", "The IRS rate was not found.");
    public static readonly Error InvalidSelection = new(
        "StandardMileageRate.InvalidSelection",
        "Choose one or more different rates of the same period."
    );
    public static readonly Error InvalidPurpose = new(
        "StandardMileageRate.InvalidPurpose",
        "The purpose must be business, medical, moving or charity."
    );
    public static readonly Error InvalidDate = new(
        "StandardMileageRate.InvalidDate",
        "The start date must be between 2000 and the end of next year."
    );
    public static readonly Error InvalidRate = new(
        "StandardMileageRate.InvalidRate",
        "The rate must be more than 0, at most 10 dollars per mile, with up to 4 decimals."
    );
    public static readonly Error InvalidDocument = new(
        "StandardMileageRate.InvalidDocument",
        "The IRS document is required and must have at most 128 characters."
    );
    public static readonly Error InvalidUrl = new(
        "StandardMileageRate.InvalidUrl",
        "The link must be an https address on irs.gov."
    );
    public static readonly Error InvalidReason = new(
        "StandardMileageRate.InvalidReason",
        "A reason of at most 500 characters is required."
    );
    public static readonly Error ActorRequired = new(
        "StandardMileageRate.ActorRequired",
        "The operator who makes the change is required."
    );
    public static readonly Error NoChange = new(
        "StandardMileageRate.NoChange",
        "The correction must change the rate, the document or the link."
    );
    public static readonly Error AlreadyPublished = new(
        "StandardMileageRate.AlreadyPublishedConflict",
        "There is already a published rate for this purpose and date. Correct it instead."
    );
    public static readonly Error NotPublished = new(
        "StandardMileageRate.StateConflict",
        "Only the published version can be changed. Reload and retry."
    );
    public static readonly Error InvalidYear = new(
        "StandardMileageRate.InvalidYear",
        "The year must be between 2000 and 2100."
    );
}
