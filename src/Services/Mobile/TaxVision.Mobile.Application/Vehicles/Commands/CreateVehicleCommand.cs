using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using Microsoft.Extensions.Options;
using TaxVision.Mobile.Application.Vehicles.Abstractions;
using TaxVision.Mobile.Domain.Vehicles;

namespace TaxVision.Mobile.Application.Vehicles.Commands;

public sealed record CreateVehicleCommand(Guid TenantId, Guid CustomerId, VehicleInput Input);

public static class CreateVehicleHandler
{
    public static async Task<Result<VehicleResponse>> Handle(
        CreateVehicleCommand command,
        IVehicleRepository vehicles,
        IUnitOfWork unitOfWork,
        IOptions<VehiclePhotoOptions> options,
        TimeProvider clock,
        CancellationToken ct
    )
    {
        var details = Details(command.Input, options.Value);
        if (details.IsFailure)
            return Result.Failure<VehicleResponse>(details.Error);
        // Límite duro: se comprueba antes de crear, en el mismo servicio.
        var max = options.Value.MaxVehiclesPerCustomer;
        if (await vehicles.CountAsync(command.TenantId, command.CustomerId, ct) >= max)
            return Result.Failure<VehicleResponse>(VehicleErrors.LimitReached(max));
        var now = clock.GetUtcNow().UtcDateTime;
        var created = Vehicle.Create(command.TenantId, command.CustomerId, details.Value, command.Input.IsDefault, now);
        if (created.IsFailure)
            return Result.Failure<VehicleResponse>(created.Error);
        if (command.Input.IsDefault)
            await vehicles.ClearDefaultAsync(command.TenantId, command.CustomerId, now, ct);
        vehicles.Add(created.Value);
        await unitOfWork.SaveChangesAsync(ct);
        return Result.Success(VehicleResponse.From(created.Value));
    }

    private static Result<VehicleDetails> Details(VehicleInput input, VehiclePhotoOptions options)
    {
        var photo = VehiclePhotoReferenceRules.Resolve(input.Photo, null, options.AcceptLegacyReference);
        return photo.IsFailure
            ? Result.Failure<VehicleDetails>(photo.Error)
            : (input with { Photo = photo.Value }).Validate();
    }
}
