using TaxVision.CloudStorage.Application.Abstractions;
using TaxVision.CloudStorage.Application.CustomerAccess;
using TaxVision.CloudStorage.Domain.Files;

namespace TaxVision.CloudStorage.Application.Files;

public sealed record InitiateUploadRequest(
    string OriginalName,
    string ContentType,
    long SizeBytes,
    OwnerType OwnerType,
    Guid? OwnerId,
    FolderType FolderType,
    int? TaxYear,
    // Subida mediada por un servicio (adjunto de chat, foto de grupo): la persona que subió. Solo cuenta con token
    // de servicio; así los avisos de revisión o bloqueo le llegan a ella y no a la cuenta del servicio.
    Guid? OnBehalfOfUserId = null
);

public sealed record InitiatedUploadResponse(
    Guid FileId,
    Uri UploadUrl,
    IReadOnlyDictionary<string, string> FormData,
    DateTime ExpiresAtUtc,
    FileStatus Status
);

public sealed record FileResponse(
    Guid Id,
    OwnerType OwnerType,
    Guid? OwnerId,
    FolderType FolderType,
    int? TaxYear,
    string OriginalName,
    string DeclaredContentType,
    string? DetectedContentType,
    long SizeBytes,
    string? ChecksumSha256,
    FileStatus Status,
    string? ScanReport,
    DateTime CreatedAtUtc,
    DateTime? ScannedAtUtc,
    // true si el archivo tiene un link de compartir vigente (indicador del listado). Lo setea solo el
    // listado de carpeta; el resto de mapeos lo dejan en false.
    bool IsShared = false,
    // Capabilities efectivas del portal (allow-all para staff); DenyReason != null solo si hay deny.
    EffectiveCapabilities? EffectiveCapabilities = null,
    string? DenyReason = null,
    // CG-07: solo para un servicio (Communication no borra una grabación con legal hold).
    bool IsLegalHeld = false
);

public sealed record DownloadUrlResponse(Guid FileId, Uri DownloadUrl, DateTime ExpiresAtUtc);

public sealed record CopyFileRequest(
    OwnerType OwnerType,
    Guid? OwnerId,
    FolderType FolderType,
    int? TaxYear,
    Guid? FolderId = null,
    // Solo lo honra un token de servicio (p. ej. Signature al dejar la copia por cliente).
    FileSourceDeclarationRequest? Source = null,
    // Igual: espacio que el servicio ya apartó para esta copia.
    Guid? ReservationId = null
);

public sealed record FileSourceDeclarationRequest(string ResourceType, Guid ResourceId, string Role);

public sealed record CopiedFileResponse(Guid FileId, FileStatus Status);

/// <summary>
/// Fase B2 — body de POST storage/files/zip. FolderIds (Fase B2.1) agrega el
/// contenido COMPLETO de cada carpeta (recursivo, incluye subcarpetas) al ZIP,
/// preservando la estructura de rutas como directorios dentro del archivo —
/// FileIds sueltos van sueltos en la raiz del ZIP. Se puede combinar ambos.
/// </summary>
public sealed record ZipDownloadRequest(IReadOnlyList<Guid> FileIds, IReadOnlyList<Guid>? FolderIds = null);

/// <summary>Fase U — body de POST storage/files/uploads/initiate-multipart.</summary>
public sealed record InitiateMultipartUploadRequest(
    string OriginalName,
    string ContentType,
    long SizeBytes,
    OwnerType OwnerType,
    Guid? OwnerId,
    FolderType FolderType,
    int? TaxYear
);

public sealed record MultipartPartUploadUrlResponse(int PartNumber, Uri UploadUrl);

public sealed record InitiatedMultipartUploadResponse(
    Guid FileId,
    string UploadId,
    IReadOnlyList<MultipartPartUploadUrlResponse> Parts,
    DateTime ExpiresAtUtc
);

/// <summary>Fase U — body de POST storage/files/{fileId}/complete-multipart.</summary>
public sealed record CompleteMultipartUploadRequest(string UploadId, IReadOnlyList<MultipartPartCompletion> Parts);

public sealed record MultipartPartCompletion(int PartNumber, string ETag);

internal static class FileResponseMapper
{
    public static FileResponse Map(FileObject file) =>
        new(
            file.Id,
            file.OwnerType,
            file.OwnerId,
            file.FolderType,
            file.TaxYear,
            file.OriginalName,
            file.DeclaredContentType,
            file.DetectedContentType,
            file.SizeBytes,
            file.ChecksumSha256,
            file.Status,
            file.ScanReport,
            file.CreatedAtUtc,
            file.ScannedAtUtc
        );

    public static FileResponse Map(TaxVision.CloudStorage.Domain.Quotas.HeldFile held) =>
        new(
            held.Id,
            held.OwnerType,
            held.OwnerId,
            held.FolderType,
            null,
            held.OriginalName,
            held.ContentType,
            null,
            held.SizeBytes,
            null,
            FileStatus.AwaitingSpace,
            null,
            held.HeldAtUtc,
            null
        );

    /// <summary>Mapea aplicando capabilities del scope — para portal con flag on, computa deny per-item.</summary>
    public static FileResponse Map(FileObject file, StorageActorScope scope) =>
        Map(file) with
        {
            EffectiveCapabilities = EffectiveCapabilities.ForFile(scope, file.Id),
            DenyReason = EffectiveCapabilities.ReasonForFile(scope, file.Id),
        };
}

internal static class FileTypeCompatibility
{
    public static bool Matches(string originalName, string detectedContentType)
    {
        var extension = Path.GetExtension(originalName).ToLowerInvariant();
        return extension switch
        {
            ".pdf" => detectedContentType == "application/pdf",
            ".doc" => detectedContentType == "application/msword",
            ".docx" => detectedContentType == "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
            ".xls" => detectedContentType == "application/vnd.ms-excel",
            ".xlsx" => detectedContentType == "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            ".ppt" => detectedContentType == "application/vnd.ms-powerpoint",
            ".pptx" => detectedContentType
                == "application/vnd.openxmlformats-officedocument.presentationml.presentation",
            ".txt" => detectedContentType == "text/plain",
            ".csv" => detectedContentType == "text/csv",
            ".rtf" => detectedContentType == "application/rtf",
            ".jpg" or ".jpeg" => detectedContentType == "image/jpeg",
            ".png" => detectedContentType == "image/png",
            ".svg" => detectedContentType == "image/svg+xml",
            ".gif" => detectedContentType == "image/gif",
            ".webp" => detectedContentType == "image/webp",
            ".zip" => detectedContentType == "application/zip",
            ".xml" => detectedContentType is "application/xml" or "text/xml",
            ".json" => detectedContentType == "application/json",
            // El HTML es texto plano sin magic bytes fuertes: los detectores suelen devolver text/plain.
            ".html" => detectedContentType is "text/html" or "text/plain",
            // Scans profesionales (Fase L1.1 — whitelist granular por FolderType).
            ".tif" or ".tiff" => detectedContentType == "image/tiff",
            // Grabaciones de meetings/calls (MediaRecorder del navegador via meeting.recording.attach)
            // y voice notes de chat (Fase Frontend 10) — un .webm solo-audio
            // suele detectarse como "audio/webm", no "video/webm".
            ".webm" => detectedContentType is "video/webm" or "audio/webm",
            ".mp4" => detectedContentType == "video/mp4",
            _ => false,
        };
    }
}
