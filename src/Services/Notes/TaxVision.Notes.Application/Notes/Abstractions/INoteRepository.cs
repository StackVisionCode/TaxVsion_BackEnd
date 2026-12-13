using BuildingBlocks.Common;
using TaxVision.Notes.Domain.Notes;

namespace TaxVision.Notes.Application.Notes.Abstractions;

/// <summary>
/// Repositorio del aggregate root <see cref="Note"/>. Todas las lecturas por tenant filtran por
/// <c>TenantId</c> explícito (el aislamiento multitenant se hace a nivel de repo, nunca se acepta
/// una query sin tenant) — la única excepción es <see cref="ListByAttachmentFileIdAsync"/>, que la
/// invoca el consumer de CloudStorage sin tenant ambiental (ver comentario del método).
/// </summary>
public interface INoteRepository
{
    /// <summary>Busca por <c>(TenantId, Id)</c> con adjuntos incluidos. Devuelve <c>null</c> si no existe o pertenece a otro tenant.</summary>
    Task<Note?> GetByIdAsync(Guid tenantId, Guid id, CancellationToken ct = default);

    /// <summary>
    /// Busca las notas con un adjunto por <c>CloudStorageFileId</c> (el mismo archivo puede estar en
    /// varias), sin filtro de tenant — la invocan los consumers de <c>FileAvailable</c>/<c>FileInfectedDetected</c>/
    /// <c>FileBlockedByPolicy</c>, que no corren dentro de un scope con tenant ambiental (Wolverine consumer).
    /// El caller debe validar <c>note.TenantId == evt.TenantId</c> en cada una (guardrail 8).
    /// </summary>
    Task<IReadOnlyList<Note>> ListByAttachmentFileIdAsync(Guid cloudStorageFileId, CancellationToken ct = default);

    /// <summary>
    /// Notas de un target polimórfico (p.ej. todas las notas de un Customer), más recientes
    /// primero — filtro de visibilidad (Fase 5, <c>NoteVisibilityPolicy.CanStaffView</c>) aplicado
    /// a nivel SQL: excluye <c>Private</c> ajenas salvo <paramref name="actorHasViewAll"/>. Empujar
    /// el filtro al query evita el bug clásico de paginar-y-luego-filtrar-en-memoria (TotalCount y
    /// tamaño de página quedarían mal si se filtrara después de traer la página).
    /// </summary>
    Task<PagedResult<Note>> ListByReferenceAsync(
        Guid tenantId,
        NoteTargetType targetType,
        Guid targetId,
        Guid actorUserId,
        bool actorHasViewAll,
        int page,
        int size,
        // Visibilidad por asignación (P2): si no es null, las notas cuyo target es un Customer solo son
        // visibles si ese cliente está asignado a este usuario (las de otros targets no se restringen).
        // null = sin restricción (customers.view_all / flag off). Opcional para no romper callers/fakes.
        Guid? assignedToUserId = null,
        CancellationToken ct = default
    );

    /// <summary>"Mis notas" — todas las creadas por un autor concreto, más recientes primero. Sin filtro de visibilidad: el autor siempre ve sus propias notas.</summary>
    Task<PagedResult<Note>> ListForAuthorAsync(
        Guid tenantId,
        Guid authorUserId,
        int page,
        int size,
        CancellationToken ct = default
    );

    /// <summary>Búsqueda simple sobre el texto plano completo (cae al preview si aún es null). Mismo filtro de visibilidad SQL que <see cref="ListByReferenceAsync"/>.</summary>
    Task<PagedResult<Note>> SearchAsync(
        Guid tenantId,
        string term,
        Guid actorUserId,
        bool actorHasViewAll,
        int page,
        int size,
        // Visibilidad por asignación (P2): ver ListByReferenceAsync.
        Guid? assignedToUserId = null,
        CancellationToken ct = default
    );

    /// <summary>
    /// Feed de la central de notas: mismo predicado de visibilidad y asignación que <see cref="ListByReferenceAsync"/>,
    /// más los filtros de <paramref name="criteria"/>. El nombre del cliente sale del directorio local en la misma consulta.
    /// </summary>
    Task<PagedResult<NoteFeedRow>> ListFeedAsync(
        Guid tenantId,
        Guid actorUserId,
        bool actorHasViewAll,
        Guid? assignedToUserId,
        NoteFeedCriteria criteria,
        int page,
        int size,
        CancellationToken ct = default
    );

    /// <summary>
    /// Títulos en vivo del historial: de las notas pedidas, solo las que el feed le mostraría al actor (mismo
    /// predicado de visibilidad y asignación). Inexistentes, borradas o de otro tenant se omiten.
    /// </summary>
    Task<IReadOnlyList<NoteTitleRow>> ListTitlesAsync(
        Guid tenantId,
        IReadOnlyCollection<Guid> ids,
        Guid actorUserId,
        bool actorHasViewAll,
        Guid? assignedToUserId,
        CancellationToken ct = default
    );

    /// <summary>
    /// Adjuntos <c>Available</c> con esos FileId en notas que el feed le mostraría al actor (mismo predicado de
    /// visibilidad y asignación): una fila por adjunto y nota. Borradas y otros tenants nunca.
    /// </summary>
    Task<IReadOnlyList<NoteAttachmentFileRow>> ListVisibleAttachmentFilesAsync(
        Guid tenantId,
        IReadOnlyCollection<Guid> fileIds,
        Guid actorUserId,
        bool actorHasViewAll,
        Guid? assignedToUserId,
        CancellationToken ct = default
    );

    /// <summary>
    /// Adjuntos con esos FileId en notas BORRADAS que el actor puede recuperar: las suyas, o todas con
    /// <c>notes.view_all</c> (<c>NoteVisibilityPolicy.CanManage</c>), con el mismo filtro de asignación.
    /// </summary>
    Task<IReadOnlyList<NoteAttachmentFileRow>> ListDeletedAttachmentFilesAsync(
        Guid tenantId,
        IReadOnlyCollection<Guid> fileIds,
        Guid actorUserId,
        bool actorHasViewAll,
        Guid? assignedToUserId,
        CancellationToken ct = default
    );

    /// <summary>
    /// ¿El cliente <paramref name="customerId"/> está asignado a <paramref name="actorUserId"/> en la
    /// proyección local de asignaciones (P2)? Gate del detalle de una nota cuyo target es un Customer.
    /// </summary>
    Task<bool> IsCustomerAssignedAsync(
        Guid tenantId,
        Guid customerId,
        Guid actorUserId,
        CancellationToken ct = default
    );

    /// <summary>
    /// CustomerPortal (<c>ListClientVisibleNotesQuery</c>): solo <see cref="NoteVisibility.ClientVisible"/>,
    /// nunca <c>Private</c>/<c>Team</c>/<c>Deleted</c> — filtro más estricto que
    /// <see cref="ListByReferenceAsync"/>, no reutilizable con él (un portal jamás tiene
    /// <c>actorHasViewAll</c> ni pasa por el chequeo de autoría).
    /// </summary>
    Task<PagedResult<Note>> ListClientVisibleAsync(
        Guid tenantId,
        NoteTargetType targetType,
        Guid targetId,
        int page,
        int size,
        CancellationToken ct = default
    );

    Task AddAsync(Note note, CancellationToken ct = default);
}

/// <summary>Id y texto plano visible (preview) de una nota, para derivar su título.</summary>
public sealed record NoteTitleRow(Guid Id, string Text);

/// <summary>Un adjunto visible con lo justo de su nota para armar la fila de la biblioteca.</summary>
public sealed record NoteAttachmentFileRow(
    Guid FileId,
    Guid NoteId,
    string Text,
    NoteVisibility Visibility,
    Guid AuthorUserId,
    NoteTargetType TargetType,
    Guid? TargetId,
    DateTime LinkedAtUtc
);
