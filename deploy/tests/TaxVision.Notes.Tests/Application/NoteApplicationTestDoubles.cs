using BuildingBlocks.Common;
using BuildingBlocks.Persistence;
using Microsoft.Extensions.Options;
using TaxVision.Notes.Application.Notes;
using TaxVision.Notes.Application.Notes.Abstractions;
using TaxVision.Notes.Application.Projections.Abstractions;
using TaxVision.Notes.Domain.Notes;
using TaxVision.Notes.Domain.Projections;
using Wolverine;
using Wolverine.Transports;

namespace TaxVision.Notes.Tests.Application;

/// <summary>
/// Fakes de mano compartidos por los tests de handlers de Fase 5 (Commands/Queries) — mismo
/// criterio que <c>PermissionsProjectionConsumersTests.cs</c>: sin Moq, solo lo mínimo que cada
/// handler realmente usa (el resto lanza <see cref="NotImplementedException"/> si algún handler
/// nuevo llegara a necesitarlo, para que el test falle explícito en vez de silencioso).
/// </summary>
internal sealed class FakeNoteRepository : INoteRepository
{
    private readonly Dictionary<Guid, Note> _byId = [];

    // P2 — asignaciones cliente↔actor que el fake reconoce (para el gate de GetNote). Vacío = nadie asignado.
    public HashSet<(Guid CustomerId, Guid UserId)> Assignments { get; } = [];

    public void Seed(Note note) => _byId[note.Id] = note;

    // Filas que devuelve ListVisibleAttachmentFilesAsync (la regla SQL se prueba en integración) y cada llamada.
    public List<NoteAttachmentFileRow> VisibleFiles { get; } = [];

    public List<(
        Guid TenantId,
        IReadOnlyCollection<Guid> FileIds,
        Guid ActorUserId,
        bool ActorHasViewAll,
        Guid? AssignedToUserId
    )> VisibleFileCalls { get; } = [];

    public Task<IReadOnlyList<NoteAttachmentFileRow>> ListVisibleAttachmentFilesAsync(
        Guid tenantId,
        IReadOnlyCollection<Guid> fileIds,
        Guid actorUserId,
        bool actorHasViewAll,
        Guid? assignedToUserId,
        CancellationToken ct = default
    )
    {
        VisibleFileCalls.Add((tenantId, fileIds, actorUserId, actorHasViewAll, assignedToUserId));
        return Task.FromResult<IReadOnlyList<NoteAttachmentFileRow>>(
            VisibleFiles.Where(row => fileIds.Contains(row.FileId)).ToList()
        );
    }

    // Adjuntos de notas borradas que el actor puede recuperar.
    public List<NoteAttachmentFileRow> DeletedFiles { get; } = [];

    public Task<IReadOnlyList<NoteAttachmentFileRow>> ListDeletedAttachmentFilesAsync(
        Guid tenantId,
        IReadOnlyCollection<Guid> fileIds,
        Guid actorUserId,
        bool actorHasViewAll,
        Guid? assignedToUserId,
        CancellationToken ct = default
    ) =>
        Task.FromResult<IReadOnlyList<NoteAttachmentFileRow>>(
            DeletedFiles.Where(row => fileIds.Contains(row.FileId)).ToList()
        );

    public Task<bool> IsCustomerAssignedAsync(
        Guid tenantId,
        Guid customerId,
        Guid actorUserId,
        CancellationToken ct = default
    ) => Task.FromResult(Assignments.Contains((customerId, actorUserId)));

    public Task<Note?> GetByIdAsync(Guid tenantId, Guid id, CancellationToken ct = default) =>
        Task.FromResult(_byId.TryGetValue(id, out var note) && note.TenantId == tenantId ? note : null);

    public Task<IReadOnlyList<Note>> ListByAttachmentFileIdAsync(
        Guid cloudStorageFileId,
        CancellationToken ct = default
    ) =>
        Task.FromResult<IReadOnlyList<Note>>(
            _byId.Values.Where(n => n.Attachments.Any(a => a.CloudStorageFileId == cloudStorageFileId)).ToList()
        );

    public Task<PagedResult<Note>> ListByReferenceAsync(
        Guid tenantId,
        NoteTargetType targetType,
        Guid targetId,
        Guid actorUserId,
        bool actorHasViewAll,
        int page,
        int size,
        Guid? assignedToUserId = null,
        CancellationToken ct = default
    )
    {
        var items = _byId
            .Values.Where(n =>
                n.TenantId == tenantId
                && n.Reference.TargetType == targetType
                && n.Reference.TargetId == targetId
                && n.Status != NoteStatus.Deleted
                && (n.Visibility != NoteVisibility.Private || n.CreatedByUserId == actorUserId || actorHasViewAll)
            )
            .ToList();
        return Task.FromResult(new PagedResult<Note>(items, page, size, items.Count));
    }

    public Task<PagedResult<Note>> ListForAuthorAsync(
        Guid tenantId,
        Guid authorUserId,
        int page,
        int size,
        CancellationToken ct = default
    )
    {
        var items = _byId
            .Values.Where(n =>
                n.TenantId == tenantId && n.CreatedByUserId == authorUserId && n.Status != NoteStatus.Deleted
            )
            .ToList();
        return Task.FromResult(new PagedResult<Note>(items, page, size, items.Count));
    }

    public Task<PagedResult<Note>> SearchAsync(
        Guid tenantId,
        string term,
        Guid actorUserId,
        bool actorHasViewAll,
        int page,
        int size,
        Guid? assignedToUserId = null,
        CancellationToken ct = default
    ) => throw new NotImplementedException();

    // Último filtro recibido por el feed (el SQL real se prueba en Integration).
    public (Guid ActorUserId, bool ActorHasViewAll, Guid? AssignedToUserId, NoteFeedCriteria Criteria)? LastFeed
    {
        get;
        private set;
    }

    public Task<PagedResult<NoteFeedRow>> ListFeedAsync(
        Guid tenantId,
        Guid actorUserId,
        bool actorHasViewAll,
        Guid? assignedToUserId,
        NoteFeedCriteria criteria,
        int page,
        int size,
        CancellationToken ct = default
    )
    {
        LastFeed = (actorUserId, actorHasViewAll, assignedToUserId, criteria);
        var items = _byId.Values.Where(n => n.TenantId == tenantId).Select(n => new NoteFeedRow(n, null)).ToList();
        return Task.FromResult(new PagedResult<NoteFeedRow>(items, page, size, items.Count));
    }

    // Último filtro de títulos recibido (el SQL real se prueba en Integration).
    public (Guid ActorUserId, bool ActorHasViewAll, Guid? AssignedToUserId)? LastTitles { get; private set; }

    public Task<IReadOnlyList<NoteTitleRow>> ListTitlesAsync(
        Guid tenantId,
        IReadOnlyCollection<Guid> ids,
        Guid actorUserId,
        bool actorHasViewAll,
        Guid? assignedToUserId,
        CancellationToken ct = default
    )
    {
        LastTitles = (actorUserId, actorHasViewAll, assignedToUserId);
        IReadOnlyList<NoteTitleRow> rows = _byId
            .Values.Where(n =>
                n.TenantId == tenantId
                && ids.Contains(n.Id)
                && n.Status != NoteStatus.Deleted
                && (n.Visibility != NoteVisibility.Private || n.CreatedByUserId == actorUserId || actorHasViewAll)
            )
            .Select(n => new NoteTitleRow(n.Id, n.Content.PlainTextPreview))
            .ToList();
        return Task.FromResult(rows);
    }

    public Task<PagedResult<Note>> ListClientVisibleAsync(
        Guid tenantId,
        NoteTargetType targetType,
        Guid targetId,
        int page,
        int size,
        CancellationToken ct = default
    )
    {
        var items = _byId
            .Values.Where(n =>
                n.TenantId == tenantId
                && n.Reference.TargetType == targetType
                && n.Reference.TargetId == targetId
                && n.Status != NoteStatus.Deleted
                && n.Visibility == NoteVisibility.ClientVisible
            )
            .ToList();
        return Task.FromResult(new PagedResult<Note>(items, page, size, items.Count));
    }

    public Task AddAsync(Note note, CancellationToken ct = default)
    {
        _byId[note.Id] = note;
        return Task.CompletedTask;
    }
}

internal sealed class FakeCustomerDirectoryRepository(bool exists = true) : ICustomerDirectoryRepository
{
    public Task<bool> ExistsAsync(Guid tenantId, Guid customerId, CancellationToken ct = default) =>
        Task.FromResult(exists);

    public Task<string?> GetDisplayNameAsync(Guid tenantId, Guid customerId, CancellationToken ct = default) =>
        throw new NotImplementedException();

    public Task<CustomerDirectoryEntry?> GetByCustomerIdAsync(
        Guid tenantId,
        Guid customerId,
        CancellationToken ct = default
    ) => throw new NotImplementedException();

    public Task AddAsync(CustomerDirectoryEntry entry, CancellationToken ct = default) =>
        throw new NotImplementedException();

    public Task UpsertImportedAsync(
        Guid tenantId,
        IReadOnlyList<ImportedDirectoryEntry> entries,
        DateTime observedAtUtc,
        CancellationToken ct = default
    ) => throw new NotImplementedException();

    public Task<IReadOnlyList<Guid>> ListTenantIdsWithMissingNamesAsync(int limit, CancellationToken ct = default) =>
        throw new NotImplementedException();

    public Task ApplyDisplayNameIfMissingAsync(
        Guid tenantId,
        Guid customerId,
        string displayName,
        CancellationToken ct = default
    ) => throw new NotImplementedException();
}

internal sealed class FakeOffboardedStaffRepository : IOffboardedStaffRepository
{
    private readonly Dictionary<(Guid TenantId, Guid UserId), OffboardedStaffProjection> _byKey = [];

    public int AddCount { get; private set; }

    public void MarkOffboarded(Guid tenantId, Guid userId) =>
        _byKey[(tenantId, userId)] = OffboardedStaffProjection.Create(tenantId, userId, DateTime.UtcNow);

    public Task<bool> IsOffboardedAsync(Guid tenantId, Guid userId, CancellationToken ct = default) =>
        Task.FromResult(_byKey.ContainsKey((tenantId, userId)));

    public Task<OffboardedStaffProjection?> GetAsync(Guid tenantId, Guid userId, CancellationToken ct = default) =>
        Task.FromResult(_byKey.GetValueOrDefault((tenantId, userId)));

    public Task AddAsync(OffboardedStaffProjection projection, CancellationToken ct = default)
    {
        _byKey[(projection.TenantId, projection.UserId)] = projection;
        AddCount++;
        return Task.CompletedTask;
    }
}

/// <summary>Lector con el gate de visibilidad sobre el repo falso; asignación apagada por defecto.</summary>
internal static class TestNoteReaders
{
    public static VisibleNoteReader For(FakeNoteRepository repo, bool assignmentEnabled = false) =>
        new(repo, Options.Create(new NotesVisibilityOptions { Enabled = assignmentEnabled }));
}

internal sealed class PassThroughHtmlSanitizer : IHtmlSanitizer
{
    public string Sanitize(string rawHtml) => rawHtml;
}

internal sealed class NoOpUnitOfWork : IUnitOfWork
{
    public int SaveCount { get; private set; }

    public Task<int> SaveChangesAsync(CancellationToken ct = default)
    {
        SaveCount++;
        return Task.FromResult(0);
    }
}

internal sealed class NoOpCorrelationContext : ICorrelationContext
{
    public string CorrelationId => "test";

    public void Set(string correlationId) { }

    public IDisposable Push(string correlationId) => new NoOpScope();

    private sealed class NoOpScope : IDisposable
    {
        public void Dispose() { }
    }
}

/// <summary>Fake mínimo de <c>IMessageBus</c> — solo captura lo publicado vía PublishAsync; el resto lanza si algún handler nuevo llegara a usarlo.</summary>
internal sealed class FakeMessageBus : IMessageBus
{
    public List<object> Published { get; } = [];

    // Opciones de cada publicación (p. ej. ScheduleDelay de ScheduleAsync).
    public List<(object Message, DeliveryOptions? Options)> PublishedWithOptions { get; } = [];

    public ValueTask PublishAsync<T>(T message, DeliveryOptions? options = null)
    {
        if (message is not null)
        {
            Published.Add(message);
            PublishedWithOptions.Add((message, options));
        }
        return ValueTask.CompletedTask;
    }

    public ValueTask SendAsync<T>(T message, DeliveryOptions? options = null) => throw new NotImplementedException();

    public ValueTask BroadcastToTopicAsync(string topicName, object message, DeliveryOptions? options = null) =>
        throw new NotImplementedException();

    public IReadOnlyList<Envelope> PreviewSubscriptions(object message) => throw new NotImplementedException();

    public IReadOnlyList<Envelope> PreviewSubscriptions(object message, DeliveryOptions options) =>
        throw new NotImplementedException();

    public IDestinationEndpoint EndpointFor(string endpointName) => throw new NotImplementedException();

    public IDestinationEndpoint EndpointFor(Uri uri) => throw new NotImplementedException();

    public Task InvokeForTenantAsync(
        string tenantId,
        object message,
        CancellationToken cancellation = default,
        TimeSpan? timeout = null
    ) => throw new NotImplementedException();

    public Task<T> InvokeForTenantAsync<T>(
        string tenantId,
        object message,
        CancellationToken cancellation = default,
        TimeSpan? timeout = null
    ) => throw new NotImplementedException();

    public string? TenantId
    {
        get => null;
        set { }
    }

    /// <summary>Si se asigna, atiende <c>InvokeAsync</c>; si no, lanza como el resto.</summary>
    public Func<object, Task>? OnInvoke { get; set; }

    public Task InvokeAsync(object message, CancellationToken cancellation = default, TimeSpan? timeout = null) =>
        OnInvoke?.Invoke(message) ?? throw new NotImplementedException();

    public Task InvokeAsync(
        object message,
        DeliveryOptions options,
        CancellationToken cancellation = default,
        TimeSpan? timeout = null
    ) => throw new NotImplementedException();

    public Task<T> InvokeAsync<T>(object message, CancellationToken cancellation = default, TimeSpan? timeout = null) =>
        throw new NotImplementedException();

    public Task<T> InvokeAsync<T>(
        object message,
        DeliveryOptions options,
        CancellationToken cancellation = default,
        TimeSpan? timeout = null
    ) => throw new NotImplementedException();

    public IAsyncEnumerable<TResponse> StreamAsync<TResponse>(
        object message,
        CancellationToken cancellation = default
    ) => throw new NotImplementedException();

    public IAsyncEnumerable<TResponse> StreamAsync<TResponse>(
        object message,
        DeliveryOptions options,
        CancellationToken cancellation = default
    ) => throw new NotImplementedException();
}
