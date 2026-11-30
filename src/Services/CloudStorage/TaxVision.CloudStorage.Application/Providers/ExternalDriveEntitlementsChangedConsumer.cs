using BuildingBlocks.Common;
using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using BuildingBlocks.Persistence;
using TaxVision.CloudStorage.Application.Abstractions;
using TaxVision.CloudStorage.Domain.Providers;
using Wolverine;

namespace TaxVision.CloudStorage.Application.Providers;

/// <summary>
/// Proyecta <c>feature.external_drive</c> (y el acceso de la suscripción) y aplica la retirada: perder el derecho
/// suspende las conexiones Active y avisa; recuperarlo dentro de la gracia las reactiva sin OAuth. Idempotente:
/// una revisión vieja se descarta y una transición repetida no se vuelve a aplicar ni a avisar.
/// </summary>
public static class ExternalDriveEntitlementsChangedConsumer
{
    public static async Task Handle(
        TenantEntitlementsChangedIntegrationEvent message,
        ITenantCloudConnectionRepository connections,
        CloudConnectionLifecycle lifecycle,
        ISystemClock clock,
        IMessageBus bus,
        IUnitOfWork unitOfWork,
        ICorrelationContext correlation,
        CancellationToken ct
    )
    {
        using var _ = correlation.Push(
            string.IsNullOrWhiteSpace(message.CorrelationId) ? message.EventId.ToString("N") : message.CorrelationId
        );

        var now = clock.UtcNow;
        var verdict = ExternalDriveEntitlement.Evaluate(
            message.EntitlementValues,
            message.GrantsAccess,
            message.SubscriptionStatus
        );
        if (!await ProjectAsync(message, verdict, connections, now, ct))
            return;

        var notices = verdict.Entitled
            ? await ReactivateAsync(message.TenantId, lifecycle, now, ct)
            : await lifecycle.SuspendAsync(message.TenantId, verdict.DenialReason!.Value, now, ct);

        // Guardado antes de publicar: un reintento no vuelve a suspender ni a avisar.
        await unitOfWork.SaveChangesAsync(ct);
        foreach (var notice in notices)
            await bus.PublishAsync(notice.ToIntegrationEvent(correlation.CorrelationId));
    }

    // Revisión vieja: no se aplica nada.
    private static async Task<bool> ProjectAsync(
        TenantEntitlementsChangedIntegrationEvent message,
        ExternalDriveVerdict verdict,
        ITenantCloudConnectionRepository connections,
        DateTime now,
        CancellationToken ct
    )
    {
        var access = await connections.GetExternalDriveAccessAsync(message.TenantId, ct);
        if (access is not null)
            return access.Apply(message.RevisionNumber, verdict.Entitled, verdict.DenialReason, now);
        connections.AddExternalDriveAccess(
            TenantExternalDriveAccess.Create(
                message.TenantId,
                message.RevisionNumber,
                verdict.Entitled,
                verdict.DenialReason,
                now
            )
        );
        return true;
    }

    private static async Task<IReadOnlyList<CloudConnectionNotice>> ReactivateAsync(
        Guid tenantId,
        CloudConnectionLifecycle lifecycle,
        DateTime now,
        CancellationToken ct
    )
    {
        await lifecycle.ReactivateAsync(tenantId, now, ct);
        return [];
    }
}
