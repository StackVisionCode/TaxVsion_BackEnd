using BuildingBlocks.Results;
using TaxVision.Mobile.Application.Vehicles.Abstractions;
using TaxVision.Mobile.Application.Vehicles.Photos;
using TaxVision.Mobile.Domain.Trips;
using TaxVision.Mobile.Domain.Vehicles;

namespace TaxVision.Mobile.Application.Staff;

public sealed record StaffGetVehiclePhotoUrlQuery(StaffCustomerScope Scope, Guid VehicleId);

/// <summary>
/// Foto de un vehículo para el personal (solo lectura). Cliente no visible o vehículo ajeno: 404, sin revelar nada.
/// </summary>
public static class StaffGetVehiclePhotoUrlHandler
{
    public static async Task<Result<VehiclePhotoUrlResponse>> Handle(
        StaffGetVehiclePhotoUrlQuery q,
        IStaffCustomerAssignments assignments,
        IVehicleRepository vehicles,
        IVehiclePhotoUrlClient urls,
        CancellationToken ct
    )
    {
        if (!await StaffCustomerAccess.CanSeeAsync(q.Scope, assignments, ct))
            return Result.Failure<VehiclePhotoUrlResponse>(TripErrors.NotFound);
        var vehicle = await vehicles.FindAsync(q.Scope.TenantId, q.Scope.CustomerId, q.VehicleId, ct);
        if (vehicle is null)
            return Result.Failure<VehiclePhotoUrlResponse>(VehicleErrors.NotFound);
        return await VehiclePhotoUrls.IssueAsync(q.Scope.TenantId, vehicle, urls, ct);
    }
}
