using BuildingBlocks.Results;
using TaxVision.Mobile.Application.Vehicles.Abstractions;
using TaxVision.Mobile.Application.Vehicles.Photos;
using TaxVision.Mobile.Domain.Vehicles;

namespace TaxVision.Mobile.Application.Vehicles.Queries;

public sealed record GetVehiclePhotoUrlQuery(Guid TenantId, Guid CustomerId, Guid VehicleId);

/// <summary>
/// URL firmada de la foto vigente del vehículo del cliente. Solo firma el archivo que el vehículo tiene como
/// vigente; nunca resuelve una referencia heredada <c>storage:&lt;guid&gt;</c> con el privilegio de servicio.
/// </summary>
public static class GetVehiclePhotoUrlHandler
{
    public static async Task<Result<VehiclePhotoUrlResponse>> Handle(
        GetVehiclePhotoUrlQuery query,
        IVehicleRepository vehicles,
        IVehiclePhotoUrlClient urls,
        CancellationToken ct
    )
    {
        var vehicle = await vehicles.FindAsync(query.TenantId, query.CustomerId, query.VehicleId, ct);
        if (vehicle is null)
            return Result.Failure<VehiclePhotoUrlResponse>(VehicleErrors.NotFound);
        return await VehiclePhotoUrls.IssueAsync(query.TenantId, vehicle, urls, ct);
    }
}
