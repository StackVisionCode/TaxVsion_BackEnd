using BuildingBlocks.Results;
using TaxVision.CloudStorage.Domain.Files;

namespace TaxVision.CloudStorage.Application.Files.Staging;

/// <summary>
/// Carpetas que un servicio puede dejar en la zona temporal sin cuenta propia de MinIO, con su prefijo, su tipo
/// y su extensión. Hoy solo la foto del vehículo (VEH-PB). Lo demás sigue con la cuenta IAM de cada servicio.
/// </summary>
public static class ServiceFileStaging
{
    public sealed record Target(string Prefix, string ContentType, string Extension);

    private static readonly IReadOnlyDictionary<FolderType, Target> Targets = new Dictionary<FolderType, Target>
    {
        [FolderType.VehiclePhotos] = new("mobile/vehicle-photos", "image/webp", ".webp"),
    };

    public static readonly Error NotAllowed = new(
        "File.StagingNotAllowed",
        "This folder does not accept staged files."
    );

    public static readonly Error Unavailable = new(
        "File.StagingUnavailable",
        "The file could not be staged right now. Try again."
    );

    public static bool TryGet(string? folderType, out FolderType folder, out Target target)
    {
        target = null!;
        return Enum.TryParse(folderType, ignoreCase: false, out folder)
            && Enum.IsDefined(folder)
            && Targets.TryGetValue(folder, out target!);
    }

    public static string ObjectKeyFor(Target target, Guid tenantId, Guid fileId) =>
        $"{target.Prefix}/{tenantId:N}/{fileId:N}{target.Extension}";
}
