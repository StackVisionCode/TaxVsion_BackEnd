using BuildingBlocks.Results;

namespace BuildingBlocks.Imaging;

/// <summary>
/// Normaliza una foto sin recortarla: valida el formato real (JPEG/PNG/WebP), aplica la orientación EXIF, reduce
/// el lado mayor a <see cref="BoundedImageOptions.MaxOutputSide"/> y re-codifica a WebP sin metadatos.
/// </summary>
public interface IBoundedImageNormalizer
{
    /// <summary>Lee el stream con tope de <see cref="BoundedImageOptions.MaxInputBytes"/> y normaliza.</summary>
    Task<Result<NormalizedImage>> NormalizeAsync(Stream input, CancellationToken cancellationToken = default);

    /// <summary>Normaliza bytes ya en memoria.</summary>
    Result<NormalizedImage> Normalize(ReadOnlySpan<byte> input);
}
