using System.Linq;
using System.Text;
using BuildingBlocks.Common;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Postmaster.Application.Abstractions;
using TaxVision.Postmaster.Application.Common;
using TaxVision.Postmaster.Application.Feedback;
using TaxVision.Postmaster.Application.Providers;
using TaxVision.Postmaster.Application.RateLimit;
using TaxVision.Postmaster.Application.Sending;
using TaxVision.Postmaster.Application.Suppression;
using TaxVision.Postmaster.Domain.Projections;
using TaxVision.Postmaster.Domain.Sending;
using TaxVision.Postmaster.Domain.Suppression;
using Wolverine;
using Wolverine.Runtime;
using Wolverine.Transports.Sending;

namespace TaxVision.Postmaster.Tests.Consumers;

/// <summary>Fake mínimo de IMessageBus — solo captura lo publicado vía PublishAsync.</summary>
internal sealed class FakeMessageBus : IMessageBus
{
    public List<object> Published { get; } = [];

    public ValueTask PublishAsync<T>(T message, DeliveryOptions? options = null)
    {
        if (message is not null)
            Published.Add(message);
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

    /// <summary>Ejecuta un comando local en línea (como InvokeAsync de Wolverine); sin configurar, lanza.</summary>
    public Func<object, Task<object?>>? OnInvoke { get; set; }

    /// <summary>Corre antes del comando; lanzar acá simula un conflicto al guardarlo.</summary>
    public Action<object>? BeforeInvoke { get; set; }

    public List<object> Invoked { get; } = [];

    public async Task InvokeAsync(object message, CancellationToken cancellation = default, TimeSpan? timeout = null)
    {
        Invoked.Add(message);
        BeforeInvoke?.Invoke(message);
        _ = await (OnInvoke ?? throw new NotImplementedException()).Invoke(message);
    }

    public Task InvokeAsync(
        object message,
        DeliveryOptions options,
        CancellationToken cancellation = default,
        TimeSpan? timeout = null
    ) => throw new NotImplementedException();

    public async Task<T> InvokeAsync<T>(
        object message,
        CancellationToken cancellation = default,
        TimeSpan? timeout = null
    )
    {
        Invoked.Add(message);
        BeforeInvoke?.Invoke(message);
        return (T)(await (OnInvoke ?? throw new NotImplementedException()).Invoke(message))!;
    }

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

internal sealed class FakeUnitOfWork : IUnitOfWork
{
    public int SaveChangesCallCount { get; private set; }

    /// <summary>
    /// Simula el backstop del índice único de <c>SentMessages</c> (plan §Fase 11, punto 4): cuando se
    /// setea, el N-ésimo <see cref="SaveChangesAsync"/> (1-indexado) lanza <see cref="ConflictException"/>
    /// en vez de completar — reproduce, sin necesitar SQL Server real, el momento exacto en que el
    /// índice único de EF revienta en el perdedor de una carrera.
    /// </summary>
    public int? ThrowConflictOnSaveChangesCall { get; set; }

    /// <summary>Hace fallar una sola vez la primera confirmación en que la condición se cumple.</summary>
    public Func<bool>? FailOnceWhen { get; set; }

    public Task<int> SaveChangesAsync(CancellationToken ct = default)
    {
        SaveChangesCallCount++;
        if (ThrowConflictOnSaveChangesCall == SaveChangesCallCount)
            throw new ConflictException(
                "Persistence.UniqueConstraint",
                "A record with the same unique values already exists."
            );
        if (FailOnceWhen?.Invoke() == true)
        {
            FailOnceWhen = null;
            throw new InvalidOperationException("Simulated commit failure.");
        }
        return Task.FromResult(0);
    }
}

internal sealed class FakeCorrelationContext : ICorrelationContext
{
    public string CorrelationId { get; private set; } = string.Empty;

    public void Set(string correlationId) => CorrelationId = correlationId;

    public IDisposable Push(string correlationId)
    {
        var previous = CorrelationId;
        CorrelationId = correlationId;
        return new Popper(this, previous);
    }

    private sealed class Popper(FakeCorrelationContext owner, string previous) : IDisposable
    {
        public void Dispose() => owner.CorrelationId = previous;
    }
}

internal sealed class FakeIdempotencyGuard : IIdempotencyGuard
{
    public IdempotencyReservationResult ReserveReturnValue { get; set; } = IdempotencyReservationResult.Reserved();
    public List<(Guid TenantId, string Key, Guid SentMessageId)> Completed { get; } = [];
    public List<(Guid TenantId, string Key)> Released { get; } = [];
    public int ReserveCount { get; private set; }

    /// <summary>
    /// Con estado: recuerda las reservas como la tabla real (nueva → Reserved, abierta → InProgress,
    /// completada → AlreadyCompleted). <see cref="Snapshot"/>/<see cref="Restore"/> simulan el rollback.
    /// </summary>
    public bool Stateful { get; set; }

    private Dictionary<(Guid, string), Guid?> _reservations = [];

    public Task<IdempotencyReservationResult> TryReserveAsync(
        Guid tenantId,
        string idempotencyKey,
        CancellationToken ct
    )
    {
        ReserveCount++;
        if (!Stateful)
            return Task.FromResult(ReserveReturnValue);

        if (!_reservations.TryGetValue((tenantId, idempotencyKey), out var sentMessageId))
        {
            _reservations[(tenantId, idempotencyKey)] = null;
            return Task.FromResult(IdempotencyReservationResult.Reserved());
        }
        return Task.FromResult(
            sentMessageId is { } id
                ? IdempotencyReservationResult.AlreadyCompleted(id)
                : IdempotencyReservationResult.InProgress()
        );
    }

    public Task CompleteAsync(Guid tenantId, string idempotencyKey, Guid sentMessageId, CancellationToken ct)
    {
        Completed.Add((tenantId, idempotencyKey, sentMessageId));
        if (Stateful)
            _reservations[(tenantId, idempotencyKey)] = sentMessageId;
        return Task.CompletedTask;
    }

    public Task ReleaseAsync(Guid tenantId, string idempotencyKey, CancellationToken ct)
    {
        Released.Add((tenantId, idempotencyKey));
        _reservations.Remove((tenantId, idempotencyKey));
        return Task.CompletedTask;
    }

    public object Snapshot() => new Dictionary<(Guid, string), Guid?>(_reservations);

    public void Restore(object snapshot) => _reservations = new((Dictionary<(Guid, string), Guid?>)snapshot);
}

internal sealed class FakeProviderResolver : IProviderResolver
{
    public ResolveResult ResolveReturnValue { get; set; } =
        new(ProviderResolutionStatus.SystemProviderMissing, null, "not configured");

    /// <summary>Lo que el consumer pidió. Sin esto no se puede probar que una campaña NO autoriza el
    /// escalón de sistema: el doble devolvería lo mismo pidiera lo que pidiera.</summary>
    public TaxVision.Postmaster.Domain.Providers.ProviderScope? LastRequestedScope { get; private set; }
    public bool? LastSystemFallbackAllowed { get; private set; }

    public Task<ResolveResult> ResolveAsync(
        Guid tenantId,
        TaxVision.Postmaster.Domain.Providers.ProviderScope requiredScope,
        ProviderPriorityHint? priorityHint,
        bool systemFallbackAllowed,
        CancellationToken ct
    )
    {
        LastRequestedScope = requiredScope;
        LastSystemFallbackAllowed = systemFallbackAllowed;
        return Task.FromResult(ResolveReturnValue);
    }

    /// <summary>CA-18: proveedor de respaldo del sistema; null = respaldo apagado.</summary>
    public ResolvedEmailProvider? BackupReturnValue { get; set; }

    public Task<ResolvedEmailProvider?> ResolveSystemBackupAsync(CancellationToken ct) =>
        Task.FromResult(BackupReturnValue);
}

internal sealed class FakeEmailSender : IEmailSender
{
    public SendResult SendReturnValue { get; set; } = new(true, "provider-msg-1", null, []);

    /// <summary>Para armar el resultado con los ids reales de los destinatarios.</summary>
    public Func<SentMessage, SendResult>? OnSend { get; set; }

    /// <summary>CA-18: el resultado según el proveedor por el que se intentó.</summary>
    public Func<ResolvedEmailProvider, SendResult>? OnSendVia { get; set; }
    public SentMessage? LastMessage { get; private set; }
    public RenderedContent? LastContent { get; private set; }

    /// <summary>Hardening Fase 9 — captura lo que el consumer realmente pasó, para probar que las
    /// referencias del evento efectivamente llegan como bytes hasta acá.</summary>
    public IReadOnlyList<InlineAssetBytes>? LastInlineAssets { get; private set; }
    public IReadOnlyList<OutboundAttachmentBytes> LastAttachments { get; private set; } = [];
    public int SendCount { get; private set; }

    public Task<SendResult> SendAsync(
        SentMessage message,
        RenderedContent content,
        ResolvedEmailProvider provider,
        IReadOnlyList<InlineAssetBytes> inlineAssets,
        IReadOnlyList<OutboundAttachmentBytes> attachments,
        CancellationToken ct
    )
    {
        SendCount++;
        LastMessage = message;
        LastContent = content;
        LastInlineAssets = inlineAssets;
        LastAttachments = attachments;
        if (OnSendVia is not null)
            return Task.FromResult(OnSendVia(provider));
        return Task.FromResult(OnSend?.Invoke(message) ?? SendReturnValue);
    }
}

internal sealed class FakeSentMessageRepository : ISentMessageRepository
{
    public List<SentMessage> Added { get; } = [];
    public List<SentMessage> Removed { get; } = [];

    public Task AddAsync(SentMessage message, CancellationToken ct = default)
    {
        Added.Add(message);
        return Task.CompletedTask;
    }

    public void Remove(SentMessage message)
    {
        Removed.Add(message);
        Added.Remove(message);
    }

    public Task<SentMessage?> GetForDispatchAsync(Guid id, CancellationToken ct = default) =>
        Task.FromResult(Added.Find(m => m.Id == id));

    public Task<SentMessage?> FindByIdempotencyKeyAsync(
        Guid tenantId,
        string idempotencyKey,
        CancellationToken ct = default
    ) => Task.FromResult(Added.Find(m => m.TenantId == tenantId && m.IdempotencyKey == idempotencyKey));

    public Task<Result<SentMessage>> GetByIdWithEventsAsync(Guid tenantId, Guid id, CancellationToken ct = default)
    {
        var message = Added.Find(m => m.Id == id && m.TenantId == tenantId);
        return Task.FromResult(
            message is null
                ? Result.Failure<SentMessage>(new Error("SentMessage.NotFound", $"SentMessage {id} not found."))
                : Result.Success(message)
        );
    }

    public Task<Result<SentMessage>> GetByIdForFeedbackAsync(Guid id, CancellationToken ct = default)
    {
        var message = Added.Find(m => m.Id == id);
        return Task.FromResult(
            message is null
                ? Result.Failure<SentMessage>(new Error("SentMessage.NotFound", $"SentMessage {id} not found."))
                : Result.Success(message)
        );
    }

    public Task<IReadOnlyList<SentMessage>> ListUnconfirmedMailboxSendsAsync(
        DateTime sinceUtc,
        IReadOnlyCollection<string> providerCodes,
        int max,
        CancellationToken ct = default
    ) => throw new NotImplementedException();

    public Task<IReadOnlyDictionary<string, int>> CountByDecisionReasonAsync(
        Guid tenantId,
        DateTime sinceUtc,
        CancellationToken ct = default
    ) => throw new NotImplementedException();

    public Task<(IReadOnlyList<SentMessage> Items, int Total)> ListForActivityAsync(
        Guid tenantId,
        SentMessageActivityFilter filter,
        int page,
        int size,
        CancellationToken ct = default
    ) => throw new NotImplementedException();

    public Task<Result<SentMessage>> GetDetailAsync(Guid tenantId, Guid id, CancellationToken ct = default) =>
        GetByIdWithEventsAsync(tenantId, id, ct);

    public Task<IReadOnlyList<PendingDeliveryRef>> ListPendingDeliveryAsync(
        DateTime sentFromUtc,
        DateTime sentToUtc,
        int max,
        CancellationToken ct = default
    ) => Task.FromResult<IReadOnlyList<PendingDeliveryRef>>([]);

    public Task<IReadOnlySet<string>> FindKnownProviderMessageIdsAsync(
        IReadOnlyCollection<string> providerMessageIds,
        CancellationToken ct = default
    ) =>
        Task.FromResult<IReadOnlySet<string>>(
            Added
                .SelectMany(m => m.Recipients)
                .Select(r => r.ProviderMessageId)
                .OfType<string>()
                .Where(providerMessageIds.Contains)
                .ToHashSet(StringComparer.Ordinal)
        );

    public Task<Result<SentMessage>> FindByInternetMessageIdForFeedbackAsync(
        string internetMessageId,
        CancellationToken ct = default
    )
    {
        var normalized = SentMessage.NormalizeMessageId(internetMessageId);
        var message = Added.Find(m => m.InternetMessageId == normalized);
        return Task.FromResult(
            message is null
                ? Result.Failure<SentMessage>(new Error("SentMessage.NotFound", "No match."))
                : Result.Success(message)
        );
    }

    public Task<Result<SentMessage>> FindByProviderMessageIdForFeedbackAsync(
        string providerMessageId,
        string recipientAddress,
        CancellationToken ct = default
    )
    {
        var address = recipientAddress.Trim().ToLowerInvariant();
        var message = Added.Find(m =>
            m.Recipients.Any(r => r.ProviderMessageId == providerMessageId && r.Address == address)
        );
        return Task.FromResult(
            message is null
                ? Result.Failure<SentMessage>(new Error("SentMessage.NotFound", "No match."))
                : Result.Success(message)
        );
    }
}

internal sealed class FakeEmailProviderRateLimiter : IEmailProviderRateLimiter
{
    public RateLimitDecision DecisionReturnValue { get; set; } = new(true, null);
    public EmailStream? LastStream { get; private set; }
    public int? LastLimitPerMinute { get; private set; }
    public int CallCount { get; private set; }

    public Task<RateLimitDecision> AcquireAsync(
        string providerCode,
        Guid tenantId,
        EmailStream stream,
        int limitPerMinute,
        CancellationToken ct = default
    )
    {
        CallCount++;
        LastStream = stream;
        LastLimitPerMinute = limitPerMinute;
        return Task.FromResult(DecisionReturnValue);
    }
}

internal sealed class FakeConnectedMailboxResolver : IConnectedMailboxResolver
{
    public MailboxResolveResult ResolveReturnValue { get; set; } =
        new(MailboxResolutionStatus.ProviderNotConfigured, null, "not configured");

    public Task<MailboxResolveResult> ResolveAsync(Guid tenantId, CancellationToken ct) =>
        Task.FromResult(ResolveReturnValue);

    public Task<MailboxResolveResult> ResolveByAccountIdAsync(Guid tenantId, Guid accountId, CancellationToken ct) =>
        Task.FromResult(ResolveReturnValue);
}

internal sealed class FakeConnectedMailboxSender : IConnectedMailboxSender
{
    public SendResult SendReturnValue { get; set; } = new(true, "connectors-msg-1", null, []);
    public SentMessage? LastMessage { get; private set; }
    public RenderedContent? LastContent { get; private set; }
    public IReadOnlyList<InlineAssetBytes> LastInlineAssets { get; private set; } = [];
    public IReadOnlyList<OutboundAttachmentBytes> LastAttachments { get; private set; } = [];
    public int SendCount { get; private set; }

    public Task<SendResult> SendAsync(
        SentMessage message,
        RenderedContent content,
        ResolvedMailbox provider,
        string? inReplyToInternetMessageId,
        IReadOnlyList<string>? references,
        string? replyToProviderMessageId,
        IReadOnlyList<OutboundAttachmentBytes> attachments,
        IReadOnlyList<InlineAssetBytes> inlineAssets,
        CancellationToken ct
    )
    {
        SendCount++;
        LastMessage = message;
        LastContent = content;
        LastInlineAssets = inlineAssets;
        LastAttachments = attachments;
        return Task.FromResult(SendReturnValue);
    }
}

internal sealed class FakeOutboundAttachmentFetcher : IOutboundAttachmentFetcher
{
    public Result<IReadOnlyList<OutboundAttachmentBytes>> FetchReturnValue { get; set; } =
        Result.Success<IReadOnlyList<OutboundAttachmentBytes>>([]);

    /// <summary>Si queda null, resuelve un adjunto sintetico por id (como hace el inline fetcher).</summary>
    public Result<IReadOnlyList<OutboundAttachmentBytes>>? FetchByIdsReturnValue { get; set; }
    public IReadOnlyList<Guid> LastRequestedFileIds { get; private set; } = [];

    public Task<Result<IReadOnlyList<OutboundAttachmentBytes>>> FetchAllAsync(
        Guid tenantId,
        IReadOnlyList<OutboundAttachmentRef> attachments,
        CancellationToken ct
    ) => Task.FromResult(FetchReturnValue);

    public Task<Result<IReadOnlyList<OutboundAttachmentBytes>>> FetchByFileIdsAsync(
        Guid tenantId,
        IReadOnlyList<Guid> fileIds,
        CancellationToken ct
    )
    {
        LastRequestedFileIds = fileIds;
        if (FetchByIdsReturnValue is not null)
            return Task.FromResult(FetchByIdsReturnValue);

        var bytes = fileIds
            .Select(id => new OutboundAttachmentBytes(
                $"{id:N}.pdf",
                "application/pdf",
                Encoding.UTF8.GetBytes($"fake-bytes-{id:N}")
            ))
            .ToList();
        return Task.FromResult(Result.Success<IReadOnlyList<OutboundAttachmentBytes>>(bytes));
    }
}

/// <summary>
/// Fake de <see cref="IInlineAssetFetcher"/> (Hardening Fase 9) — por default devuelve un
/// <see cref="InlineAssetBytes"/> "sintético" por cada <see cref="InlineAsset"/> recibido (bytes
/// determinísticos derivados del ContentId), así que un test puede probar que lo que entra
/// (referencias del evento) efectivamente sale (bytes en <c>IEmailSender.SendAsync</c>) sin acoplarse
/// a la implementación real de CloudStorage. <see cref="FetchReturnValue"/> permite simular una falla
/// de fetch (degradación con gracia, ver <c>FetchInlineAssetBytesAsync</c> del consumer).
/// </summary>
internal sealed class FakeInlineAssetFetcher : IInlineAssetFetcher
{
    public Result<IReadOnlyList<InlineAssetBytes>>? FetchReturnValue { get; set; }
    public IReadOnlyList<InlineAsset>? LastRequested { get; private set; }
    public List<Guid> RequestedTenantIds { get; } = [];

    public Task<Result<IReadOnlyList<InlineAssetBytes>>> FetchAllAsync(
        Guid tenantId,
        IReadOnlyList<InlineAsset> inlineAssets,
        CancellationToken ct
    )
    {
        LastRequested = inlineAssets;
        RequestedTenantIds.Add(tenantId);
        if (FetchReturnValue is not null)
            return Task.FromResult(FetchReturnValue);

        var bytes = inlineAssets
            .Select(a => new InlineAssetBytes(
                a.ContentId,
                Encoding.UTF8.GetBytes($"fake-bytes-{a.ContentId}"),
                a.ContentType,
                $"{a.ContentId}.png"
            ))
            .ToList();
        return Task.FromResult(Result.Success<IReadOnlyList<InlineAssetBytes>>(bytes));
    }
}

internal sealed class FakeSuppressionListRepository : ISuppressionListRepository
{
    /// <summary>Seed rápido para tests de suppression-check pre-send (Fase 7) — no pasa por AddAsync.</summary>
    public HashSet<string> SuppressedAddresses { get; } = [];

    public List<SuppressionListEntry> Entries { get; } = [];

    public Task AddAsync(SuppressionListEntry entry, CancellationToken ct = default)
    {
        Entries.Add(entry);
        return Task.CompletedTask;
    }

    public Task<Result<SuppressionListEntry>> GetByAddressAsync(
        Guid tenantId,
        string emailAddress,
        CancellationToken ct = default
    )
    {
        var normalized = SuppressionListEntry.NormalizeAddress(emailAddress);
        var entry = Entries.Find(e => e.TenantId == tenantId && e.EmailAddress == normalized);
        return Task.FromResult(
            entry is null
                ? Result.Failure<SuppressionListEntry>(
                    new Error("SuppressionListEntry.NotFound", $"'{emailAddress}' is not suppressed.")
                )
                : Result.Success(entry)
        );
    }

    public Task<SuppressionListEntry?> GetByIdAsync(Guid tenantId, Guid id, CancellationToken ct = default) =>
        Task.FromResult(Entries.Find(e => e.TenantId == tenantId && e.Id == id));

    public Task<IReadOnlyList<SuppressionListEntry>> ListAsync(
        Guid tenantId,
        string? addressFilter,
        SuppressionReason? reasonFilter,
        int page,
        int pageSize,
        CancellationToken ct = default
    ) => throw new NotImplementedException();

    public Task<IReadOnlySet<string>> GetSuppressedAsync(
        Guid tenantId,
        IReadOnlyCollection<string> normalizedAddresses,
        CancellationToken ct = default
    ) => Task.FromResult<IReadOnlySet<string>>(normalizedAddresses.Where(SuppressedAddresses.Contains).ToHashSet());

    public Task<bool> RemoveAsync(Guid tenantId, string emailAddress, CancellationToken ct = default) =>
        throw new NotImplementedException();
}

internal sealed class FakeTenantDirectoryRepository : ITenantDirectoryRepository
{
    public Dictionary<Guid, string> Names { get; } = [];

    // Nombre comercial del perfil de la oficina para las oficinas de Names.
    public Dictionary<Guid, string?> DisplayNames { get; } = [];

    // Correo de contacto del perfil (Reply-To de los correos que salen en nombre de la oficina).
    public Dictionary<Guid, string?> ContactEmails { get; } = [];

    public Task<TenantDirectoryEntry?> FindAsync(Guid tenantId, CancellationToken ct = default)
    {
        if (!Names.TryGetValue(tenantId, out var name))
            return Task.FromResult<TenantDirectoryEntry?>(null);

        var entry = TenantDirectoryEntry.Create(tenantId, name, "oficina", DateTime.UtcNow);
        if (DisplayNames.TryGetValue(tenantId, out var displayName) || ContactEmails.ContainsKey(tenantId))
            entry.ApplyProfile(1, displayName, DateTime.UtcNow, ContactEmails.GetValueOrDefault(tenantId));
        return Task.FromResult<TenantDirectoryEntry?>(entry);
    }

    public Task UpsertAsync(
        Guid tenantId,
        string name,
        string subDomain,
        DateTime nowUtc,
        CancellationToken ct = default
    )
    {
        Names[tenantId] = name;
        return Task.CompletedTask;
    }

    public Task<IReadOnlySet<Guid>> GetKnownTenantIdsAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlySet<Guid>>(Names.Keys.ToHashSet());
}
