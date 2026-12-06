using BuildingBlocks.Results;

namespace TaxVision.Auth.Domain.Platform;

public static class OperatorNoticeErrors
{
    public static readonly Error TextInvalid = new(
        "OperatorNotice.TextInvalid",
        $"The notice text must have {OperatorNoticeVersion.MinTextLength} to {OperatorNoticeVersion.MaxTextLength} characters."
    );
    public static readonly Error SelfPublish = new(
        "OperatorNotice.SelfPublish",
        "Another operator must publish the notice you drafted."
    );
    public static readonly Error PublishedIsImmutable = new(
        "OperatorNotice.PublishedIsImmutable",
        "A published notice cannot change. Draft a new version instead."
    );
    public static readonly Error NotFound = new("OperatorNotice.NotFound", "The notice version was not found.");
    public static readonly Error NoneCurrent = new(
        "OperatorNotice.NoneCurrent",
        "There is no published confidentiality notice yet."
    );
    public static readonly Error ActorRequired = new(
        "OperatorNotice.ActorRequired",
        "The operator who drafts or publishes the notice is required."
    );
}
