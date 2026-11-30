using System.Text;
using BuildingBlocks.Messaging.CloudStorageIntegrationEvents;
using TaxVision.Mobile.Application.Vehicles.Abstractions;

namespace TaxVision.Mobile.Application.Vehicles.Photos;

/// <summary>
/// Mensajes hacia CloudStorage para la foto del vehículo. Dueño <c>Customer/{customerId}</c> en la carpeta
/// <c>VehiclePhotos</c> y origen <c>vehicle</c>/<c>photo</c>: el borrado se verifica contra ese mismo dueño y esa
/// carpeta, así nunca toca un archivo ajeno.
/// </summary>
public static class VehiclePhotoMessages
{
    public const string OwnerType = "Customer";
    public const string FolderType = "VehiclePhotos";
    public const string RequestingService = "mobile";
    public const string DeletionSource = "mobile.vehicle_photos";
    public const string ResourceType = "vehicle";
    public const string Role = "photo";

    public static class Reasons
    {
        public const string Replaced = "vehicle_photo_replaced";
        public const string Removed = "vehicle_photo_removed";
        public const string Orphaned = "vehicle_photo_orphaned";
        public const string VehicleDeleted = "vehicle_deleted";
        public const string CustomerArchived = "customer_archived";
    }

    public static bool IsVehiclePhoto(string? ownerType, string? folderType) =>
        string.Equals(ownerType, OwnerType, StringComparison.OrdinalIgnoreCase)
        && string.Equals(folderType, FolderType, StringComparison.OrdinalIgnoreCase);

    /// <summary>Nombre visible <c>vehicle-&lt;PLATE&gt;.webp</c>, con la matrícula saneada a A-Z, 0-9 y guion.</summary>
    public static string OriginalNameFor(string plate)
    {
        var clean = new StringBuilder(plate.Length);
        foreach (var c in plate.ToUpperInvariant())
            if (c is (>= 'A' and <= 'Z') or (>= '0' and <= '9'))
                clean.Append(c);
            else if (clean.Length > 0 && clean[^1] != '-')
                clean.Append('-');
        var safe = clean.ToString().Trim('-');
        return safe.Length == 0 ? "vehicle.webp" : $"vehicle-{safe}.webp";
    }

    public static SaveFileRequestedIntegrationEvent SaveRequested(
        Guid tenantId,
        Guid customerId,
        Guid vehicleId,
        Guid fileId,
        VehiclePhotoSource source,
        string originalName,
        string contentType,
        long sizeBytes,
        Guid actorUserId,
        string correlationId
    ) =>
        new()
        {
            TenantId = tenantId,
            CorrelationId = correlationId,
            FileId = fileId,
            RequestingService = RequestingService,
            SourceBucket = source.Bucket,
            SourceObjectKey = source.ObjectKey,
            ActorId = actorUserId,
            OwnerType = OwnerType,
            OwnerId = customerId,
            FolderType = FolderType,
            TaxYear = null,
            OriginalName = originalName,
            ContentType = contentType,
            SizeBytes = sizeBytes,
            SourceResourceType = ResourceType,
            SourceResourceId = vehicleId,
            SourceRole = Role,
        };

    /// <summary>Un solo mensaje con todos los archivos; cada uno con el dueño y la carpeta esperados.</summary>
    public static FilesDeletionRequestedIntegrationEvent Deletion(
        Guid tenantId,
        Guid customerId,
        Guid referenceId,
        IReadOnlyList<Guid> fileIds,
        string reason,
        string correlationId
    ) =>
        new()
        {
            TenantId = tenantId,
            CorrelationId = correlationId,
            SourceService = DeletionSource,
            SourceReferenceId = referenceId,
            Reason = reason,
            Files = fileIds
                .Select(fileId => new FileDeletionTarget
                {
                    FileId = fileId,
                    ExpectedOwnerType = OwnerType,
                    ExpectedOwnerId = customerId,
                    ExpectedFolderType = FolderType,
                })
                .ToList(),
        };
}
