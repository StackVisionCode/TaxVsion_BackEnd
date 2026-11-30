using BuildingBlocks.Common;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Mobile.Application.Vehicles.Abstractions;
using TaxVision.Mobile.Application.Vehicles.Photos;
using TaxVision.Mobile.Domain.Vehicles;
using Wolverine;

namespace TaxVision.Mobile.Application.Vehicles.Commands;

public sealed record RemoveVehiclePhotoCommand(Guid TenantId, Guid CustomerId, Guid VehicleId);

/// <summary>Quita la foto (vigente y pendiente). Guarda primero y después pide el borrado. Sin foto: no-op.</summary>
public static class RemoveVehiclePhotoHandler
{
    public static async Task<Result> Handle(
        RemoveVehiclePhotoCommand command,
        IVehicleRepository vehicles,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        ICorrelationContext correlation,
        TimeProvider clock,
        CancellationToken ct
    )
    {
        var vehicle = await vehicles.FindAsync(command.TenantId, command.CustomerId, command.VehicleId, ct);
        if (vehicle is null)
            return Result.Failure(VehicleErrors.NotFound);
        var files = vehicle.RemovePhoto(clock.GetUtcNow().UtcDateTime);
        if (files.Count == 0)
            return Result.Success();
        await unitOfWork.SaveChangesAsync(ct);
        await bus.PublishAsync(
            VehiclePhotoMessages.Deletion(
                command.TenantId,
                command.CustomerId,
                vehicle.Id,
                files,
                VehiclePhotoMessages.Reasons.Removed,
                correlation.CorrelationId
            )
        );
        return Result.Success();
    }
}
