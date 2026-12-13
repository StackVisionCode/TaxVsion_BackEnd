using BuildingBlocks.Common;
using BuildingBlocks.Messaging.AuthIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Tenancy;
using TaxVision.Notification.Application.Abstractions;
using TaxVision.Notification.Domain.Recipients;

namespace TaxVision.Notification.Application.Consumers;

/// <summary>
/// Quien deja de ser administrador deja de recibir los avisos de administrador, y quien pasa a serlo los
/// recibe. La fila que ya existe no se toca: puede estar apagada porque la cuenta está desactivada.
/// </summary>
public static class RecipientProjectionUserRolesChangedConsumer
{
    private const string TenantAdmin = "TenantAdmin";

    public static async Task Handle(
        UserRolesChangedIntegrationEvent evt,
        ITenantOwnerProjectionRepository owners,
        IUnitOfWork unitOfWork,
        ICorrelationContext correlation,
        CancellationToken ct
    )
    {
        if (evt.TenantId == PlatformTenant.Id || string.IsNullOrWhiteSpace(evt.ActorType))
            return;

        using (correlation.Push(Correlation.From(evt.CorrelationId, evt.EventId)))
        {
            var existing = await owners.GetByUserAsync(evt.TenantId, evt.UserId, ct);
            var isAdministrator = string.Equals(evt.ActorType, TenantAdmin, StringComparison.OrdinalIgnoreCase);
            if (isAdministrator == existing is not null)
                return;

            if (existing is not null)
                owners.Remove(existing);
            else
                await owners.AddAsync(TenantOwnerProjection.Create(evt.TenantId, evt.UserId, evt.OccurredOn), ct);
            await unitOfWork.SaveChangesAsync(ct);
        }
    }
}
