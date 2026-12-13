using BuildingBlocks.Domain;

namespace TaxVision.Notes.Domain.Notes;

/// <summary>
/// F2-06 (PB-03): versión anterior del texto de una nota, con quién la reemplazó y cuándo. Entidad hija de
/// <see cref="Note"/>; solo la crea <see cref="Note.UpdateContent"/>. Se borra con la nota en la purga.
/// </summary>
public sealed class NoteRevision
{
    public Guid Id { get; }
    public Guid NoteId { get; }
    public string PreviousContentHtml { get; }

    [UserReference(UserReferenceKind.Provenance, Note = "Quién reemplazó esta versión; historial.")]
    public Guid EditedByUserId { get; }
    public DateTime EditedAtUtc { get; }

    private NoteRevision(Guid id, Guid noteId, string previousContentHtml, Guid editedByUserId, DateTime editedAtUtc)
    {
        Id = id;
        NoteId = noteId;
        PreviousContentHtml = previousContentHtml;
        EditedByUserId = editedByUserId;
        EditedAtUtc = editedAtUtc;
    }

    internal static NoteRevision Create(
        Guid noteId,
        string previousContentHtml,
        Guid editedByUserId,
        DateTime nowUtc
    ) => new(Guid.NewGuid(), noteId, previousContentHtml, editedByUserId, nowUtc);
}
