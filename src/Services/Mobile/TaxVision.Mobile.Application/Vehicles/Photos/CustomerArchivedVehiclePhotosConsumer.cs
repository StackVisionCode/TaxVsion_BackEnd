using BuildingBlocks.Common;
using BuildingBlocks.Messaging.CustomerIntegrationEvents;
using BuildingBlocks.Persistence;
using TaxVision.Mobile.Application.Vehicles.Abstractions;
using Wolverine;

namespace TaxVision.Mobile.Application.Vehicles.Photos;

/// <summary>
/// Cliente archivado: se quitan las fotos de sus vehículos y se pide su borrado en un solo mensaje. Los vehículos
/// se conservan y las fotos no vuelven al reactivar (VEH-012). Una reentrega ya no encuentra fotos: no-op.
/// </summary>
public static class CustomerArchivedVehiclePhotosConsumer
{
    public static async Task Handle(
        CustomerArchivedIntegrationEvent msg,
        IVehicleRepository vehicles,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        ICorrelationContext correlation,
        TimeProvider clock,
        CancellationToken ct
    )
    {
        using var _ = correlation.Push(
            string.IsNullOrWhiteSpace(msg.CorrelationId) ? msg.EventId.ToString("N") : msg.CorrelationId
        );

        var withPhotos = await vehicles.ListWithPhotosAsync(msg.TenantId, msg.CustomerId, ct);
        var now = clock.GetUtcNow().UtcDateTime;
        var files = withPhotos.SelectMany(vehicle => vehicle.RemovePhoto(now)).ToList();
        if (files.Count == 0)
            return;

        await unitOfWork.SaveChangesAsync(ct);
        await bus.PublishAsync(
            VehiclePhotoMessages.Deletion(
                msg.TenantId,
                msg.CustomerId,
                msg.CustomerId,
                files,
                VehiclePhotoMessages.Reasons.CustomerArchived,
                correlation.CorrelationId
            )
        );
    }
}
