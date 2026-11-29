using BuildingBlocks.Results;

namespace TaxVision.Notes.Domain.Notes;

/// <summary>
/// Errores de dominio de <see cref="Note"/>. <see cref="NotFound"/>/<see cref="Forbidden"/> se usan
/// en Application (post-fetch tenant/owner checks, guardrail 8), nunca dentro del aggregate.
/// </summary>
public static class NoteErrors
{
    public static readonly Error Deleted = new("Note.Deleted", "The note was deleted.");
    public static readonly Error ReferenceTargetRequired = new(
        "Note.ReferenceTargetRequired",
        "The reference type requires a TargetId."
    );
    public static readonly Error ContentEmpty = new("Note.ContentEmpty", "The content cannot be empty.");
    public static readonly Error ContentTooLong = new("Note.ContentTooLong", "The content exceeds the maximum length.");
    public static readonly Error AttachmentDuplicate = new("Note.AttachmentDuplicate", "The file is already attached.");
    public static readonly Error AttachmentLimit = new(
        "Note.AttachmentLimit",
        "The maximum number of attachments was exceeded."
    );
    public static readonly Error AttachmentNotFound = new("Note.AttachmentNotFound", "Attachment not found.");
    public static readonly Error InvalidTransition = new("Note.InvalidTransition", "Invalid status transition.");
    public static readonly Error NotFound = new("Note.NotFound", "Note not found.");
    public static readonly Error Forbidden = new("Note.Forbidden", "You are not authorized to access this note.");
    public static readonly Error InvalidFeedFilter = new("Note.InvalidFeedFilter", "Invalid feed filter.");
}
