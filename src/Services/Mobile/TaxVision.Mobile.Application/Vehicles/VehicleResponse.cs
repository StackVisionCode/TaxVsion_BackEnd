using TaxVision.Mobile.Domain.Vehicles;

namespace TaxVision.Mobile.Application.Vehicles;

/// <param name="Photo">Legado de solo lectura (<c>storage:&lt;guid&gt;</c> o URL ya guardada). No cambia de tipo.</param>
/// <param name="VehiclePhoto">Foto nueva, aditiva. Listar no firma ninguna URL.</param>
public sealed record VehicleResponse(
    Guid Id,
    string Plate,
    string? Make,
    string? Model,
    int? Year,
    string? Color,
    string? Photo,
    decimal CurrentMileage,
    bool IsDefault,
    DateTime CreatedAt,
    DateTime UpdatedAt,
    VehiclePhotoResponse? VehiclePhoto = null
)
{
    public static VehicleResponse From(Vehicle vehicle) =>
        new(
            vehicle.Id,
            vehicle.Details.Plate,
            vehicle.Details.Make,
            vehicle.Details.Model,
            vehicle.Details.Year,
            vehicle.Details.Color,
            vehicle.Details.Photo,
            vehicle.Details.CurrentMileage,
            vehicle.IsDefault,
            vehicle.CreatedAtUtc,
            vehicle.UpdatedAtUtc,
            VehiclePhotoResponse.From(vehicle.Photo)
        );
}
