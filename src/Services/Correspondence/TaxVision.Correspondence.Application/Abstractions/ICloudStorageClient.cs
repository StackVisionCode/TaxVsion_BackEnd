using BuildingBlocks.Results;

namespace TaxVision.Correspondence.Application.Abstractions;

/// <summary>
/// Cliente M2M hacia CloudStorage.Api (<c>POST /storage/files/{id}/download-url</c>) — mismo
/// patrón que <c>CloudStorageOutboundAttachmentFetcher</c> de Postmaster (D3 Compose) y
/// <c>SignatureCloudStorageClient.DownloadAsync</c>: Correspondence no descarga los bytes del
/// attachment ya subido, solo pide una URL presignada de corta duración y se la devuelve al
/// caller HTTP (<c>GetAttachmentDownloadUrlHandler</c>, Fase 8).
/// </summary>
public interface ICloudStorageClient
{
    Task<Result<CloudStorageDownloadUrl>> GetDownloadUrlAsync(
        Guid tenantId,
        Guid fileId,
        CancellationToken ct = default
    );

    /// <summary>
    /// <c>GET /storage/files/{id}</c> con el token M2M del tenant: "existe en esta oficina". No dice si un
    /// empleado lo puede ver; para eso, <see cref="GetFileMetadataAsUserAsync"/>.
    /// </summary>
    Task<Result<CloudStorageFileMetadata>> GetFileMetadataAsync(
        Guid tenantId,
        Guid fileId,
        CancellationToken ct = default
    );

    /// <summary>
    /// <c>GET /storage/files/{id}</c> con el token del empleado del pedido (CN-01). 403/404 →
    /// <c>CloudStorageClient.Forbidden</c>/<c>FileNotRegistered</c>; sin token o sin respuesta, otro fallo.
    /// </summary>
    Task<Result<CloudStorageFileMetadata>> GetFileMetadataAsUserAsync(Guid fileId, CancellationToken ct = default);
}

public sealed record CloudStorageDownloadUrl(Uri DownloadUrl, DateTime ExpiresAtUtc);
