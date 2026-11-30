using BuildingBlocks.Common;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Mobile.Application.Trips.Abstractions;
using TaxVision.Mobile.Application.Vehicles.Abstractions;
using TaxVision.Mobile.Application.Vehicles.Photos;
using TaxVision.Mobile.Domain.Trips;
using TaxVision.Mobile.Domain.Vehicles;
using Wolverine;

namespace TaxVision.Mobile.Application.Vehicles.Commands;

public sealed record DeleteVehicleCommand(Guid TenantId, Guid CustomerId, Guid Id);

/// <summary>Borra el vehículo y, después de guardar, pide el borrado de su foto vigente y pendiente.</summary>
public static class DeleteVehicleHandler
{
    public static async Task<Result> Handle(
        DeleteVehicleCommand command,
        IVehicleRepository vehicles,
        IUnitOfWork unitOfWork,
        ITripRepository trips,
        IMessageBus bus,
        ICorrelationContext correlation,
        CancellationToken ct
    )
    {
        var vehicle = await vehicles.FindAsync(command.TenantId, command.CustomerId, command.Id, ct);
        if (vehicle is null)
            return Result.Failure(VehicleErrors.NotFound);
        if (await trips.HasVehicleTripsAsync(command.TenantId, command.CustomerId, command.Id, ct))
            return Result.Failure(TripErrors.VehicleInUse);
        var files = vehicle.PhotoFiles();
        vehicles.Remove(vehicle);
        await unitOfWork.SaveChangesAsync(ct);
        if (files.Count > 0)
            await bus.PublishAsync(
                VehiclePhotoMessages.Deletion(
                    command.TenantId,
                    command.CustomerId,
                    vehicle.Id,
                    files,
                    VehiclePhotoMessages.Reasons.VehicleDeleted,
                    correlation.CorrelationId
                )
            );
        return Result.Success();
    }
}
