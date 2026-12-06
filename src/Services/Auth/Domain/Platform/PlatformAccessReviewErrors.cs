using BuildingBlocks.Results;

namespace TaxVision.Auth.Domain.Platform;

public static class PlatformAccessReviewErrors
{
    public static readonly Error NotFound = new("AccessReview.NotFound", "The access review was not found.");
    public static readonly Error ReviewerRequired = new("AccessReview.ReviewerRequired", "The reviewer is required.");
    public static readonly Error ReviewerNotAllowed = new(
        "AccessReview.ReviewerNotAllowed",
        "Only an active platform operator who can manage access reviews can record one."
    );
    public static readonly Error DecisionsRequired = new(
        "AccessReview.DecisionsRequired",
        "An access review needs a decision for every active operator."
    );
    public static readonly Error DecisionsIncomplete = new(
        "AccessReview.DecisionsIncomplete",
        "Every active platform operator needs a decision. Reload the list and review the missing operators."
    );
    public static readonly Error UnknownOperator = new(
        "AccessReview.UnknownOperator",
        "A decision is for someone who is not an active platform operator. Reload the list and try again."
    );
    public static readonly Error DuplicateDecision = new(
        "AccessReview.DuplicateDecision",
        "Each operator can have only one decision."
    );
    public static readonly Error InvalidDecision = new(
        "AccessReview.InvalidDecision",
        "The decision must be Keep or Revoke."
    );
    public static readonly Error NoteTooLong = new(
        "AccessReview.NoteTooLong",
        $"A note can have at most {PlatformAccessReview.MaxNoteLength} characters."
    );
}
