using BuildingBlocks.Results;

namespace TaxVision.Mobile.Application.Vehicles.Abstractions;

/// <summary>Dónde quedó la foto en la zona temporal de CloudStorage, para pedir su alta por evento.</summary>
public sealed record VehiclePhotoSource(string Bucket, string ObjectKey);

/// <summary>
/// Entrega los bytes ya normalizados a la zona temporal de CloudStorage (endpoint interno M2M). No publica nada:
/// el handler guarda la pendiente y después pide el alta. Mobile no tiene cuenta de MinIO.
/// </summary>
public interface IVehiclePhotoStorage
{
    Task<Result<VehiclePhotoSource>> StageAsync(
        Guid tenantId,
        Guid fileId,
        byte[] content,
        string contentType,
        CancellationToken ct
    );
}
