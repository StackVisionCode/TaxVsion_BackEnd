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

    /// <summary>Todas las carpetas de la zona temporal (para buscar huérfanos).</summary>
    public static IEnumerable<Target> AllTargets => Targets.Values;

    /// <summary>Inversa de <see cref="ObjectKeyFor"/>: oficina y archivo de una clave de la zona temporal.</summary>
    public static bool TryParseObjectKey(Target target, string objectKey, out Guid tenantId, out Guid fileId)
    {
        tenantId = Guid.Empty;
        fileId = Guid.Empty;
        var prefix = target.Prefix + "/";
        if (
            !objectKey.StartsWith(prefix, StringComparison.Ordinal)
            || !objectKey.EndsWith(target.Extension, StringComparison.Ordinal)
        )
            return false;
        var parts = objectKey[prefix.Length..^target.Extension.Length].Split('/');
        return parts.Length == 2
            && Guid.TryParseExact(parts[0], "N", out tenantId)
            && Guid.TryParseExact(parts[1], "N", out fileId);
    }
}
