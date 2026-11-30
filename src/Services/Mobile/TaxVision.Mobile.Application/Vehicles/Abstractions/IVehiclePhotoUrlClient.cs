using BuildingBlocks.Results;

namespace TaxVision.Mobile.Application.Vehicles.Abstractions;

/// <summary>URL firmada y corta de la foto vigente.</summary>
public sealed record VehiclePhotoUrlResponse(Guid FileId, Uri Url, DateTime ExpiresAtUtc);

/// <summary>Pide a CloudStorage la URL firmada con el token de servicio de Mobile.</summary>
public interface IVehiclePhotoUrlClient
{
    Task<Result<VehiclePhotoUrlResponse>> GetUrlAsync(Guid tenantId, Guid fileId, CancellationToken ct);
}
