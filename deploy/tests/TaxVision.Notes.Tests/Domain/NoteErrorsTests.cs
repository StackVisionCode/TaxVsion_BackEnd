using BuildingBlocks.Results;
using TaxVision.Notes.Domain.Notes;

namespace TaxVision.Notes.Tests.Domain;

// El mensaje es la fuente inglesa del catálogo de errores del front; los códigos no cambian.
public sealed class NoteErrorsTests
{
    public static TheoryData<Error, string, string> Errors =>
        new()
        {
            { NoteErrors.Deleted, "Note.Deleted", "The note was deleted." },
            {
                NoteErrors.ReferenceTargetRequired,
                "Note.ReferenceTargetRequired",
                "The reference type requires a TargetId."
            },
            { NoteErrors.ContentEmpty, "Note.ContentEmpty", "The content cannot be empty." },
            { NoteErrors.ContentTooLong, "Note.ContentTooLong", "The content exceeds the maximum length." },
            { NoteErrors.AttachmentDuplicate, "Note.AttachmentDuplicate", "The file is already attached." },
            { NoteErrors.AttachmentLimit, "Note.AttachmentLimit", "The maximum number of attachments was exceeded." },
            { NoteErrors.AttachmentNotFound, "Note.AttachmentNotFound", "Attachment not found." },
            { NoteErrors.InvalidTransition, "Note.InvalidTransition", "Invalid status transition." },
            { NoteErrors.NotFound, "Note.NotFound", "Note not found." },
            { NoteErrors.Forbidden, "Note.Forbidden", "You are not authorized to access this note." },
            { NoteErrors.InvalidFeedFilter, "Note.InvalidFeedFilter", "Invalid feed filter." },
        };

    [Theory]
    [MemberData(nameof(Errors))]
    public void Keeps_the_code_and_has_an_english_message(Error error, string code, string message)
    {
        Assert.Equal(code, error.Code);
        Assert.Equal(message, error.Message);
        Assert.Null(error.Params);
    }
}
