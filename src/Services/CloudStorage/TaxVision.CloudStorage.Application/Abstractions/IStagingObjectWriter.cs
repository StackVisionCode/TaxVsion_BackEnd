namespace TaxVision.CloudStorage.Application.Abstractions;

/// <summary>Escribe bytes en un bucket. Lo usa solo la zona temporal de servicio; no toca la base.</summary>
public interface IStagingObjectWriter
{
    Task WriteAsync(string bucket, string objectKey, byte[] content, string contentType, CancellationToken ct);
}
