using System.Text;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.CloudStorage.Application.Abstractions;
using TaxVision.CloudStorage.Domain.Audit;
using TaxVision.CloudStorage.Domain.Files;

namespace TaxVision.CloudStorage.Application.Exports;

/// <summary>Archivo disponible de la oficina, solo con lo que necesita la exportación.</summary>
public sealed record OfficeExportFile(
    Guid Id,
    Guid? FolderId,
    OwnerType OwnerType,
    Guid? OwnerId,
    FolderType FolderType,
    string? SourceResourceType,
    string ObjectKey,
    string OriginalName,
    long SizeBytes,
    string? ChecksumSha256,
    DateTime CreatedAtUtc
);

/// <summary>Carpeta navegable viva de la oficina, con su ruta materializada ("/Clients/Ana").</summary>
public sealed record OfficeExportFolder(Guid Id, string RelativePath);

/// <summary>Lectura de todos los archivos y carpetas de una oficina para su exportación.</summary>
public interface IOfficeFilesExportReader
{
    /// <summary>Archivos <see cref="FileStatus.Available"/> de la oficina, del más viejo al más nuevo.</summary>
    Task<IReadOnlyList<OfficeExportFile>> ListAvailableFilesAsync(Guid tenantId, CancellationToken ct);

    Task<IReadOnlyList<OfficeExportFolder>> ListFoldersAsync(Guid tenantId, CancellationToken ct);
}

/// <summary>Un archivo ya ubicado dentro del ZIP.</summary>
public sealed record OfficeFilesExportEntry(
    Guid FileId,
    string ObjectKey,
    string EntryName,
    long SizeBytes,
    DateTime UploadedAtUtc,
    string? ChecksumSha256
);

public sealed record OfficeFilesExportPlan(IReadOnlyList<OfficeFilesExportEntry> Entries);

public sealed record PrepareOfficeFilesExportQuery(
    Guid TenantId,
    Guid ActorId,
    StorageActorScope Scope,
    RequestAuditContext Audit
);

/// <summary>
/// Qué entra en la exportación de la oficina. Lo privado de cada miembro no entra: la biblioteca tampoco se lo
/// muestra al TenantAdmin (chats, llamadas, notas y buzones personales los decide su servicio dueño por persona,
/// y CloudStorage no sabe de quién es cada uno). El resto sigue las reglas de CloudStorage para esa persona.
/// </summary>
public static class OfficeFilesExportPolicy
{
    /// <summary>
    /// Lo que solo entrega su dueño (<see cref="FileReadGate.IsOwnerMediated(OwnerType, FolderType, string?)"/>) más
    /// los adjuntos enviados desde un buzón de un miembro. La foto del vehículo es del cliente y el recibo de la
    /// suscripción es de la oficina, no de un miembro.
    /// </summary>
    public static bool IsMemberPrivate(OwnerType ownerType, FolderType folderType, string? sourceResourceType) =>
        (
            FileReadGate.IsOwnerMediated(ownerType, folderType, sourceResourceType)
            && folderType != FolderType.VehiclePhotos
            && ownerType != OwnerType.SaaSPayment
        ) || (ownerType == OwnerType.User && folderType == FolderType.EmailOutgoing);

    public static bool Includes(OfficeExportFile file, StorageActorScope scope) =>
        !scope.IsCustomerPortal
        && !IsMemberPrivate(file.OwnerType, file.FolderType, file.SourceResourceType)
        && IsAssigned(file, scope)
        && IsReadable(file, scope);

    // Recorte por asignación del resolver (sin customers.view_all).
    private static bool IsAssigned(OfficeExportFile file, StorageActorScope scope) =>
        scope.BypassAssignmentFilter
        || file.OwnerType != OwnerType.Customer
        || (file.OwnerId is { } customerId && scope.AssignedCustomerIds.Contains(customerId));

    // Facturas y firma piden el permiso de su módulo (FileReadGate).
    private static bool IsReadable(OfficeExportFile file, StorageActorScope scope) =>
        scope.ReadableSurfaces is null
        || FileReadGate.SurfaceOf(file.OwnerType) is not { } surface
        || scope.ReadableSurfaces.Contains(surface);
}

/// <summary>
/// Rutas dentro del ZIP: la carpeta navegable del archivo, o <c>Unfiled/&lt;categoría&gt;</c> si no tiene. Cada
/// segmento se sanea para Windows, macOS y Linux, y un nombre repetido en la misma carpeta lleva <c>_1</c>, <c>_2</c>…
/// sin distinguir mayúsculas.
/// </summary>
public static class OfficeFilesExportLayout
{
    public const string ManifestName = "manifest.csv";
    public const string UnfiledFolder = "Unfiled";
    private const int MaxSegmentLength = 120;
    private const int MaxExtensionLength = 16;

    private static readonly char[] InvalidChars = ['\\', '/', ':', '*', '?', '"', '<', '>', '|'];

    private static readonly HashSet<string> ReservedNames = new(
        [
            "CON",
            "PRN",
            "AUX",
            "NUL",
            .. Enumerable.Range(1, 9).Select(n => $"COM{n}"),
            .. Enumerable.Range(1, 9).Select(n => $"LPT{n}"),
        ],
        StringComparer.OrdinalIgnoreCase
    );

    public static IReadOnlyList<OfficeFilesExportEntry> Build(
        IReadOnlyList<OfficeExportFile> files,
        IReadOnlyList<OfficeExportFolder> folders
    )
    {
        var directoryOf = folders.ToDictionary(folder => folder.Id, folder => DirectoryOf(folder.RelativePath));
        // Una carpeta y un archivo no pueden compartir ruta; el manifiesto ocupa la suya en la raíz.
        var directories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var directory in directoryOf.Values)
            AddWithAncestors(directories, directory);
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ManifestName };

        var entries = new List<OfficeFilesExportEntry>(files.Count);
        foreach (var file in files)
        {
            var directory =
                file.FolderId is { } folderId && directoryOf.TryGetValue(folderId, out var path)
                    ? path
                    : $"{UnfiledFolder}/{file.FolderType.ToSegment()}";
            AddWithAncestors(directories, directory);
            var entryName = Reserve(used, directories, directory, Sanitize(file.OriginalName));
            entries.Add(
                new OfficeFilesExportEntry(
                    file.Id,
                    file.ObjectKey,
                    entryName,
                    file.SizeBytes,
                    file.CreatedAtUtc,
                    file.ChecksumSha256
                )
            );
        }
        return entries;
    }

    /// <summary>Un segmento de ruta válido: sin separadores ni caracteres prohibidos, sin punto final y acotado.</summary>
    public static string Sanitize(string? segment)
    {
        var builder = new StringBuilder(segment?.Length ?? 0);
        foreach (var c in segment ?? string.Empty)
            builder.Append(char.IsControl(c) || InvalidChars.Contains(c) ? '_' : c);
        var value = builder.ToString().Trim().TrimEnd('.', ' ');
        if (value.Length == 0)
            return "_";

        if (value.Length > MaxSegmentLength)
        {
            var extension = Path.GetExtension(value);
            if (extension.Length > MaxExtensionLength)
                extension = string.Empty;
            var cut = MaxSegmentLength - extension.Length;
            if (char.IsHighSurrogate(value[cut - 1]))
                cut--;
            value = value[..cut].TrimEnd('.', ' ') + extension;
        }

        return ReservedNames.Contains(Path.GetFileNameWithoutExtension(value)) ? "_" + value : value;
    }

    private static string DirectoryOf(string relativePath)
    {
        var segments = relativePath
            .Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Select(segment => Sanitize(segment))
            .ToList();
        if (segments.Count == 0)
            return UnfiledFolder;
        if (string.Equals(segments[0], ManifestName, StringComparison.OrdinalIgnoreCase))
            segments[0] = "_" + segments[0];
        return string.Join('/', segments);
    }

    private static void AddWithAncestors(HashSet<string> directories, string directory)
    {
        for (var path = directory; path.Length > 0; path = path.Contains('/') ? path[..path.LastIndexOf('/')] : "")
        {
            if (!directories.Add(path))
                return;
        }
    }

    private static string Reserve(HashSet<string> used, HashSet<string> directories, string directory, string name)
    {
        var stem = Path.GetFileNameWithoutExtension(name);
        var extension = Path.GetExtension(name);
        var candidate = $"{directory}/{name}";
        for (var n = 1; used.Contains(candidate) || directories.Contains(candidate); n++)
            candidate = $"{directory}/{stem}_{n}{extension}";
        used.Add(candidate);
        return candidate;
    }
}

/// <summary>
/// Arma el plan de la exportación de la oficina y la audita; no escribe bytes (el controlador los pasa del
/// almacén a la respuesta uno a uno). Sin auditoría no sale el ZIP.
/// </summary>
public static class PrepareOfficeFilesExportHandler
{
    public const string AuditAction = "export.office_files";

    public static async Task<Result<OfficeFilesExportPlan>> Handle(
        PrepareOfficeFilesExportQuery query,
        IOfficeFilesExportReader reader,
        IStorageAuditRepository audit,
        ISystemClock clock,
        IUnitOfWork unitOfWork,
        CancellationToken ct
    )
    {
        var files = await reader.ListAvailableFilesAsync(query.TenantId, ct);
        var folders = await reader.ListFoldersAsync(query.TenantId, ct);
        var entries = OfficeFilesExportLayout.Build(
            files.Where(file => OfficeFilesExportPolicy.Includes(file, query.Scope)).ToList(),
            folders
        );

        audit.Add(
            StorageAccessLog.Create(
                query.TenantId,
                null,
                query.ActorId,
                AuditAction,
                "success",
                query.Audit.IpAddress,
                query.Audit.UserAgent,
                query.Audit.CorrelationId,
                $"files={entries.Count};bytes={entries.Sum(entry => entry.SizeBytes)}",
                clock.UtcNow
            )
        );
        await unitOfWork.SaveChangesAsync(ct);

        return Result.Success(new OfficeFilesExportPlan(entries));
    }
}
