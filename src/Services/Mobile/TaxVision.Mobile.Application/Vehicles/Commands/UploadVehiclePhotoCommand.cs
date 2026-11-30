using BuildingBlocks.Common;
using BuildingBlocks.Imaging;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Mobile.Application.Vehicles.Abstractions;
using TaxVision.Mobile.Application.Vehicles.Photos;
using TaxVision.Mobile.Domain.Vehicles;
using Wolverine;

namespace TaxVision.Mobile.Application.Vehicles.Commands;

public sealed record UploadVehiclePhotoCommand(
    Guid TenantId,
    Guid CustomerId,
    Guid ActorUserId,
    Guid VehicleId,
    byte[] Content
);

public sealed record UploadVehiclePhotoResponse(Guid FileId, string Status);

/// <summary>
/// Sube la foto del vehículo, en el orden del avatar: acceso → normalizar (WebP sin metadatos) → entregar a la
/// zona temporal de CloudStorage → guardar la pendiente → recién entonces pedir el alta. Si la entrega falla, el
/// vehículo no cambia.
/// </summary>
public static class UploadVehiclePhotoHandler
{
    public static async Task<Result<UploadVehiclePhotoResponse>> Handle(
        UploadVehiclePhotoCommand command,
        IVehicleRepository vehicles,
        IBoundedImageNormalizer normalizer,
        IVehiclePhotoStorage storage,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        ICorrelationContext correlation,
        TimeProvider clock,
        CancellationToken ct
    )
    {
        // Acceso antes que la imagen: decodificar cuesta CPU y memoria.
        var vehicle = await vehicles.FindAsync(command.TenantId, command.CustomerId, command.VehicleId, ct);
        if (vehicle is null)
            return Result.Failure<UploadVehiclePhotoResponse>(VehicleErrors.NotFound);

        using var input = new MemoryStream(command.Content, writable: false);
        var normalized = await normalizer.NormalizeAsync(input, ct);
        if (normalized.IsFailure)
            return Result.Failure<UploadVehiclePhotoResponse>(VehiclePhotoImageErrors.ToVehiclePhoto(normalized.Error));

        var image = normalized.Value;
        var fileId = Guid.NewGuid();
        var staged = await storage.StageAsync(command.TenantId, fileId, image.Content, image.ContentType, ct);
        if (staged.IsFailure)
            return Result.Failure<UploadVehiclePhotoResponse>(VehiclePhotoErrors.StorageUnavailable);

        vehicle.BeginPhotoChange(fileId, clock.GetUtcNow().UtcDateTime);
        await unitOfWork.SaveChangesAsync(ct);
        await bus.PublishAsync(SaveRequested(command, vehicle, fileId, staged.Value, image, correlation));
        return Result.Success(new UploadVehiclePhotoResponse(fileId, VehiclePhotoResponse.Processing));
    }

    private static BuildingBlocks.Messaging.CloudStorageIntegrationEvents.SaveFileRequestedIntegrationEvent SaveRequested(
        UploadVehiclePhotoCommand command,
        Vehicle vehicle,
        Guid fileId,
        VehiclePhotoSource source,
        NormalizedImage image,
        ICorrelationContext correlation
    ) =>
        VehiclePhotoMessages.SaveRequested(
            command.TenantId,
            command.CustomerId,
            vehicle.Id,
            fileId,
            source,
            VehiclePhotoMessages.OriginalNameFor(vehicle.Details.Plate),
            image.ContentType,
            image.Content.LongLength,
            command.ActorUserId,
            correlation.CorrelationId
        );
}
