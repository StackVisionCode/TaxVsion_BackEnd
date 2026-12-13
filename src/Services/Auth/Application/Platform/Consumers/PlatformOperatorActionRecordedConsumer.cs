using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using Microsoft.Extensions.Logging;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Domain.Platform;
using Wolverine;

namespace TaxVision.Auth.Application.Platform.Consumers;

/// <summary>
/// Guarda cada acción de operador una sola vez. Tres barreras: inbox durable, comprobación previa por
/// <c>EventId</c> e índice único (si dos copias llegan a la vez, la segunda se descarta).
/// </summary>
public static class PlatformOperatorActionRecordedConsumer
{
    private const string UniqueViolation = "Persistence.UniqueConstraint";

    /// <summary>F1-10 (PC-03): una misma acción del mismo operador sobre la oficina se avisa una vez por hora.</summary>
    public static readonly TimeSpan NoticeWindow = TimeSpan.FromHours(1);

    // Ya tienen su propio aviso (emergencia, vista previa) o no deben alertar a quien subió el material (PC-07).
    private static readonly string[] NoticeExcludedPrefixes = ["emergency_grant.", "cloudstorage.moderation."];

    public static async Task Handle(
        PlatformOperatorActionRecordedIntegrationEvent evt,
        IPlatformAuditStore store,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        ILogger<PlatformAuditEntry> logger,
        CancellationToken ct
    )
    {
        // Solo la oficina de plataforma registra acciones de operador.
        if (evt.TenantId != PlatformTenant.Id)
        {
            logger.LogWarning(
                "Operator action {EventId} from {SourceService} ignored: tenant {TenantId} is not the platform.",
                evt.EventId,
                evt.SourceService,
                evt.TenantId
            );
            return;
        }

        if (await store.ExistsAsync(evt.EventId, ct))
            return;

        var entry = PlatformAuditEntry.Record(
            evt.EventId,
            evt.OperatorUserId,
            evt.Action,
            evt.ResourceType,
            evt.ResourceId,
            evt.TargetTenantId,
            evt.Outcome,
            evt.Reason,
            evt.TicketId,
            evt.BeforeJson,
            evt.AfterJson,
            evt.IsSensitiveRead,
            evt.IpMasked,
            evt.SourceService,
            evt.CorrelationId,
            evt.OccurredOn,
            DateTime.UtcNow
        );
        if (entry.IsFailure)
        {
            logger.LogError(
                "Operator action {EventId} ({Action}) from {SourceService} by {OperatorUserId} could not be stored: {Error}",
                evt.EventId,
                evt.Action,
                evt.SourceService,
                evt.OperatorUserId,
                entry.Error.Message
            );
            return;
        }

        var notice = await NoticeForAsync(evt, entry.Value, store, ct);
        store.Add(entry.Value);
        try
        {
            await unitOfWork.SaveChangesAsync(ct);
        }
        catch (ConflictException conflict) when (conflict.Code == UniqueViolation)
        {
            store.Discard(entry.Value);
            return;
        }

        // Guardar antes de publicar: el aviso a la oficina sale por el outbox del handler.
        if (notice is not null)
            await bus.PublishAsync(notice);
    }

    /// <summary>Aviso a la oficina sin notas, IP ni operador (D-21); null si no corresponde.</summary>
    private static async Task<TaxOffixAccessRecordedIntegrationEvent?> NoticeForAsync(
        PlatformOperatorActionRecordedIntegrationEvent evt,
        PlatformAuditEntry entry,
        IPlatformAuditStore store,
        CancellationToken ct
    )
    {
        if (
            evt.TargetTenantId is not { } office
            || office == PlatformTenant.Id
            || office == Guid.Empty
            || evt.Outcome != PlatformOperatorActionOutcomes.Succeeded
            || NoticeExcludedPrefixes.Any(prefix => evt.Action.StartsWith(prefix, StringComparison.Ordinal))
        )
            return null;
        if (await store.HasSimilarSinceAsync(office, evt.OperatorUserId, evt.Action, evt.OccurredOn - NoticeWindow, ct))
            return null;
        return new TaxOffixAccessRecordedIntegrationEvent
        {
            TenantId = office,
            AuditEntryId = entry.Id,
            Action = evt.Action,
            SourceService = evt.SourceService,
            IsSensitiveRead = evt.IsSensitiveRead,
            TicketId = evt.TicketId,
            CorrelationId = evt.CorrelationId,
        };
    }
}
