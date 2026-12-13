using BuildingBlocks.Common;
using BuildingBlocks.Messaging.TenantIntegrationEvents;
using BuildingBlocks.Persistence;
using TaxVision.Campaigns.Domain.Offices;

namespace TaxVision.Campaigns.Application.Unsubscribes;

/// <summary>
/// MAIL-02: la oficina guardó su perfil; el pie del correo de campañas toma su nombre comercial y su dirección
/// postal. Ordenado por versión e idempotente.
/// </summary>
public static class OfficeProfileChangedConsumer
{
    public static async Task Handle(
        TenantProfileChangedIntegrationEvent evt,
        IOfficeFooterRefRepository offices,
        IUnitOfWork unitOfWork,
        ICorrelationContext correlation,
        CancellationToken ct
    )
    {
        using (
            correlation.Push(
                string.IsNullOrWhiteSpace(evt.CorrelationId) ? evt.EventId.ToString("N") : evt.CorrelationId
            )
        )
        {
            var existing = await offices.GetAsync(evt.ProfileTenantId, ct);
            var row = existing ?? OfficeFooterRef.Create(evt.ProfileTenantId);
            var name = string.IsNullOrWhiteSpace(evt.DisplayName) ? evt.LegalName : evt.DisplayName;
            if (!row.Apply(evt.Version, name, evt.ResolvePostalAddress()?.ToSingleLine(), DateTime.UtcNow, evt.Email))
                return;
            if (existing is null)
                await offices.AddAsync(row, ct);
            await unitOfWork.SaveChangesAsync(ct);
        }
    }
}
