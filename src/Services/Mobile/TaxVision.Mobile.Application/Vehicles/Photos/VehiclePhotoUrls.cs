using BuildingBlocks.Results;
using TaxVision.Mobile.Application.Vehicles.Abstractions;
using TaxVision.Mobile.Domain.Vehicles;

namespace TaxVision.Mobile.Application.Vehicles.Photos;

/// <summary>Firma solo la foto vigente del vehículo (INV-5). Sin vigente: 404 de la foto.</summary>
public static class VehiclePhotoUrls
{
    public static async Task<Result<VehiclePhotoUrlResponse>> IssueAsync(
        Guid tenantId,
        Vehicle vehicle,
        IVehiclePhotoUrlClient urls,
        CancellationToken ct
    )
    {
        if (vehicle.Photo.CurrentFileId is not { } fileId)
            return Result.Failure<VehiclePhotoUrlResponse>(VehiclePhotoErrors.NotFound);
        var issued = await urls.GetUrlAsync(tenantId, fileId, ct);
        return issued.IsSuccess
            ? issued
            : Result.Failure<VehiclePhotoUrlResponse>(
                issued.Error.Code == VehiclePhotoErrors.NotFound.Code
                    ? VehiclePhotoErrors.NotFound
                    : VehiclePhotoErrors.StorageUnavailable
            );
    }
}
