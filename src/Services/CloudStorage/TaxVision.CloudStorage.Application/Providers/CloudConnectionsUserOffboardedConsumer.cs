using BuildingBlocks.Authorization;
using BuildingBlocks.Common;
using BuildingBlocks.Messaging.AuthIntegrationEvents;
using BuildingBlocks.Messaging.CloudStorageIntegrationEvents;
using BuildingBlocks.Persistence;
using Microsoft.Extensions.Logging;
using TaxVision.CloudStorage.Application.Abstractions;
using TaxVision.CloudStorage.Domain.Providers;
using Wolverine;

namespace TaxVision.CloudStorage.Application.Providers;

/// <summary>
/// Al RETIRAR o DESACTIVAR a una persona: las conexiones de nube de la oficina ligadas a ella (su cuenta o
/// autorizadas por ella) NO se revocan — son de la oficina. D-93: las Active se pausan (dejan de copiar y
/// conservan el token) y todas quedan para revisión; se avisa a quienes administran el almacenamiento, que
/// las reanudan, reconectan o desconectan. Idempotente (una ya marcada no se re-marca ni re-avisa) y sin
/// asumir orden: si la oficina reconectó después, no se toca. Descarta además sus <c>state</c> OAuth pendientes.
/// </summary>
public static class CloudConnectionsUserOffboardedConsumer
{
    public static Task Handle(
        UserOffboardedIntegrationEvent msg,
        ITenantCloudConnectionRepository connections,
        ISystemClock clock,
        IMessageBus bus,
        IUnitOfWork unitOfWork,
        ICorrelationContext correlation,
        ILogger<TenantCloudConnection> logger,
        CancellationToken ct
    ) =>
        PauseLinkedAsync(
            new Leaver(msg.TenantId, msg.UserId, msg.Email, msg.RemovedAtUtc, Deactivated: false),
            Correlation(msg),
            connections,
            clock,
            bus,
            unitOfWork,
            correlation,
            logger,
            ct
        );

    /// <summary>D-93: desactivar también pausa la copia de quien la conectó (la reanuda un administrador).</summary>
    public static Task Handle(
        UserDeactivatedIntegrationEvent msg,
        ITenantCloudConnectionRepository connections,
        ISystemClock clock,
        IMessageBus bus,
        IUnitOfWork unitOfWork,
        ICorrelationContext correlation,
        ILogger<TenantCloudConnection> logger,
        CancellationToken ct
    ) =>
        PauseLinkedAsync(
            new Leaver(msg.TenantId, msg.UserId, msg.Email, msg.OccurredOn, Deactivated: true),
            Correlation(msg),
            connections,
            clock,
            bus,
            unitOfWork,
            correlation,
            logger,
            ct
        );

    private sealed record Leaver(Guid TenantId, Guid UserId, string? Email, DateTime LeftAtUtc, bool Deactivated);

    private static string Correlation(BuildingBlocks.Messaging.IntegrationEvent msg) =>
        string.IsNullOrWhiteSpace(msg.CorrelationId) ? msg.EventId.ToString("N") : msg.CorrelationId;

    private static async Task PauseLinkedAsync(
        Leaver leaver,
        string correlationId,
        ITenantCloudConnectionRepository connections,
        ISystemClock clock,
        IMessageBus bus,
        IUnitOfWork unitOfWork,
        ICorrelationContext correlation,
        ILogger<TenantCloudConnection> logger,
        CancellationToken ct
    )
    {
        using var _ = correlation.Push(correlationId);

        // Un intento de conexión que dejó a medias no debe poder completarse.
        var discardedStates = await connections.DiscardOAuthStatesInitiatedByAsync(leaver.TenantId, leaver.UserId, ct);

        var tenantConnections = await connections.ListByTenantAsync(leaver.TenantId, ct);
        var now = clock.UtcNow;
        var flagged = new List<(TenantCloudConnection Connection, string Reason)>();
        foreach (var connection in tenantConnections)
        {
            // Una revocada ya no guarda credencial: nada que revisar.
            if (!connection.HoldsToken)
                continue;
            // Reconectada después por otro = ya la revisó alguien vigente; si la terminó él, no.
            if (connection.ConnectedAtUtc > leaver.LeftAtUtc && connection.ConnectedByUserId != leaver.UserId)
                continue;
            if (connection.LinkedReasonFor(leaver.UserId, leaver.Email, leaver.Deactivated) is not { } reason)
                continue;
            var paused = connection.IsActive
                ? connection.Pause(reason, CloudConnectionAuditEntry.SystemActor, now)
                : null;
            if (paused is { IsSuccess: true })
            {
                connections.AddAudit(paused.Value);
                flagged.Add((connection, reason));
            }
            else if (connection.RequireReview(reason, now))
                flagged.Add((connection, reason));
        }

        if (flagged.Count == 0 && discardedStates == 0)
            return;

        // Guardado antes de publicar: un reintento no re-avisa lo que ya quedó marcado.
        await unitOfWork.SaveChangesAsync(ct);

        foreach (var (connection, reason) in flagged)
            await bus.PublishAsync(
                new CloudConnectionReviewRequiredIntegrationEvent
                {
                    TenantId = leaver.TenantId,
                    CorrelationId = correlation.CorrelationId,
                    ConnectionId = connection.Id,
                    Provider = connection.Provider,
                    AccountEmail = connection.AccountEmail,
                    Reason = reason,
                    OffboardedUserId = leaver.UserId,
                    AudiencePermission = CloudStoragePermissions.SettingsManage,
                    FlaggedAtUtc = now,
                }
            );

        logger.LogInformation(
            "User {UserId} left (deactivated: {Deactivated}): paused or flagged {Count} office cloud connection(s) and discarded {States} pending connect attempt(s) in tenant {TenantId}.",
            leaver.UserId,
            leaver.Deactivated,
            flagged.Count,
            discardedStates,
            leaver.TenantId
        );
    }
}
