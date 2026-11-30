using BuildingBlocks.Common;
using BuildingBlocks.Messaging.CloudStorageIntegrationEvents;
using BuildingBlocks.Persistence;
using TaxVision.Mobile.Application.Vehicles.Abstractions;

namespace TaxVision.Mobile.Application.Vehicles.Photos;

/// <summary>
/// Un archivo se borró desde fuera (revisión de contenido, retiro legal): si era la foto vigente o pendiente de un
/// vehículo, se suelta la referencia. El evento solo trae el id; un archivo desconocido no escribe nada.
/// </summary>
public static class VehiclePhotoFileDeletedConsumer
{
    public static async Task Handle(
        FileDeletedIntegrationEvent msg,
        IVehicleRepository vehicles,
        IUnitOfWork unitOfWork,
        ICorrelationContext correlation,
        TimeProvider clock,
        CancellationToken ct
    )
    {
        using var _ = correlation.Push(
            string.IsNullOrWhiteSpace(msg.CorrelationId) ? msg.EventId.ToString("N") : msg.CorrelationId
        );

        var vehicle = await vehicles.FindByPhotoFileAsync(msg.TenantId, msg.FileId, ct);
        if (vehicle is null || !vehicle.ReleasePhotoFile(msg.FileId, clock.GetUtcNow().UtcDateTime))
            return;
        await unitOfWork.SaveChangesAsync(ct);
    }
}
