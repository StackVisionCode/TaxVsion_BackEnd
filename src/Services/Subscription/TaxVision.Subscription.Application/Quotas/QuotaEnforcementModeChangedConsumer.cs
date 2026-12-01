using BuildingBlocks.Common;
using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using BuildingBlocks.Persistence;
using TaxVision.Subscription.Domain.Quotas;

namespace TaxVision.Subscription.Application.Quotas;

/// <summary>
/// Inv. 08 F3: proyecta el modo que publica el servicio dueño de cada cupo. Idempotente: un aviso más viejo que el
/// vigente se descarta y uno repetido se vuelve a aplicar. Un modo desconocido no se proyecta (sigue sin confirmar).
/// </summary>
public static class QuotaEnforcementModeChangedConsumer
{
    public static async Task Handle(
        QuotaEnforcementModeChangedIntegrationEvent evt,
        IQuotaEnforcementModeRepository repository,
        IUnitOfWork unitOfWork,
        ICorrelationContext correlation,
        CancellationToken ct
    )
    {
        using (correlation.Push(evt.CorrelationId))
        {
            if (
                !Enum.TryParse<QuotaEnforcementState>(evt.Mode, ignoreCase: true, out var mode) || !Enum.IsDefined(mode)
            )
                return;

            var receivedAtUtc = DateTime.UtcNow;
            var existing = await repository.GetForUpdateAsync(evt.Key, ct);
            if (existing is not null)
            {
                if (existing.ApplyIfNotOlder(evt.OwnerContext, mode, evt.ChangedAtUtc, receivedAtUtc))
                    await unitOfWork.SaveChangesAsync(ct);
                return;
            }

            var created = QuotaEnforcementModeProjection.Create(
                evt.Key,
                evt.OwnerContext,
                mode,
                evt.ChangedAtUtc,
                receivedAtUtc
            );
            if (created.IsFailure)
                return;
            await repository.AddAsync(created.Value, ct);
            await unitOfWork.SaveChangesAsync(ct);
        }
    }
}
