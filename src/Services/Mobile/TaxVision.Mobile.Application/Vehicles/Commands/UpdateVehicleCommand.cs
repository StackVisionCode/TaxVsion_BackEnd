using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using Microsoft.Extensions.Options;
using TaxVision.Mobile.Application.Vehicles.Abstractions;
using TaxVision.Mobile.Domain.Vehicles;

namespace TaxVision.Mobile.Application.Vehicles.Commands;

public sealed record UpdateVehicleCommand(Guid TenantId, Guid CustomerId, Guid Id, VehicleInput Input);

/// <summary>Editar los datos no crea, cambia ni borra la foto nueva; <c>photo</c> sigue las reglas del legado.</summary>
public static class UpdateVehicleHandler
{
    public static async Task<Result<VehicleResponse>> Handle(
        UpdateVehicleCommand command,
        IVehicleRepository vehicles,
        IUnitOfWork unitOfWork,
        IOptions<VehiclePhotoOptions> options,
        TimeProvider clock,
        CancellationToken ct
    )
    {
        var vehicle = await vehicles.FindAsync(command.TenantId, command.CustomerId, command.Id, ct);
        if (vehicle is null)
            return Result.Failure<VehicleResponse>(VehicleErrors.NotFound);
        var photo = VehiclePhotoReferenceRules.Resolve(
            command.Input.Photo,
            vehicle.Details.Photo,
            options.Value.AcceptLegacyReference
        );
        if (photo.IsFailure)
            return Result.Failure<VehicleResponse>(photo.Error);
        var details = (command.Input with { Photo = photo.Value }).Validate();
        if (details.IsFailure)
            return Result.Failure<VehicleResponse>(details.Error);
        var now = clock.GetUtcNow().UtcDateTime;
        if (command.Input.IsDefault)
            await vehicles.ClearDefaultAsync(command.TenantId, command.CustomerId, now, ct);
        vehicle.Update(details.Value, command.Input.IsDefault, now);
        await unitOfWork.SaveChangesAsync(ct);
        return Result.Success(VehicleResponse.From(vehicle));
    }
}
