using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using Microsoft.Extensions.Logging;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Domain.Platform;

namespace TaxVision.Auth.Application.Platform.Consumers;

/// <summary>
/// Guarda cada acción de operador una sola vez. Tres barreras: inbox durable, comprobación previa por
/// <c>EventId</c> e índice único (si dos copias llegan a la vez, la segunda se descarta).
/// </summary>
public static class PlatformOperatorActionRecordedConsumer
{
    private const string UniqueViolation = "Persistence.UniqueConstraint";

    public static async Task Handle(
        PlatformOperatorActionRecordedIntegrationEvent evt,
        IPlatformAuditStore store,
        IUnitOfWork unitOfWork,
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

        store.Add(entry.Value);
        try
        {
            await unitOfWork.SaveChangesAsync(ct);
        }
        catch (ConflictException conflict) when (conflict.Code == UniqueViolation)
        {
            store.Discard(entry.Value);
        }
    }
}
