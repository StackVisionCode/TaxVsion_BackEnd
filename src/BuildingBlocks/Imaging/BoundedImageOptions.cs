namespace BuildingBlocks.Imaging;

/// <summary>
/// Límites del normalizador sin recorte (<see cref="BoundedImageNormalizer"/>). Los valores por defecto son los de
/// la foto del vehículo: 8 MB de entrada, lado mayor de salida 1280 px, lado corto mínimo 200 px.
/// </summary>
public sealed record BoundedImageOptions
{
    public const long DefaultMaxInputBytes = 8 * 1024 * 1024;

    /// <summary>Tamaño máximo del archivo subido, en bytes.</summary>
    public long MaxInputBytes { get; init; } = DefaultMaxInputBytes;

    /// <summary>Ancho × alto máximo declarado en el encabezado (anti bomba de descompresión).</summary>
    public long MaxPixels { get; init; } = 40_000_000;

    /// <summary>Lado máximo declarado en el encabezado, en píxeles.</summary>
    public int MaxSide { get; init; } = 12_000;

    /// <summary>Lado corto mínimo de la imagen de entrada.</summary>
    public int MinSide { get; init; } = 200;

    /// <summary>Lado mayor de la salida. Se conserva la proporción y nunca se agranda.</summary>
    public int MaxOutputSide { get; init; } = 1280;

    /// <summary>Calidad WebP con pérdida (1-100).</summary>
    public int Quality { get; init; } = 80;

    /// <summary>Decodificaciones simultáneas por proceso: un PNG de 40 MP ocupa ~160 MB en memoria.</summary>
    public int MaxConcurrency { get; init; } = 2;

    internal void Validate()
    {
        if (MaxConcurrency <= 0)
            throw new ArgumentOutOfRangeException(nameof(MaxConcurrency), MaxConcurrency, "Must be positive.");
        if (MaxInputBytes <= 0)
            throw new ArgumentOutOfRangeException(nameof(MaxInputBytes), MaxInputBytes, "Must be positive.");
        if (MaxPixels <= 0)
            throw new ArgumentOutOfRangeException(nameof(MaxPixels), MaxPixels, "Must be positive.");
        if (MaxSide <= 0)
            throw new ArgumentOutOfRangeException(nameof(MaxSide), MaxSide, "Must be positive.");
        if (MaxOutputSide <= 0 || MaxOutputSide > MaxSide)
            throw new ArgumentOutOfRangeException(
                nameof(MaxOutputSide),
                MaxOutputSide,
                "Must be between 1 and MaxSide."
            );
        if (MinSide <= 0 || MinSide > MaxOutputSide)
            throw new ArgumentOutOfRangeException(nameof(MinSide), MinSide, "Must be between 1 and MaxOutputSide.");
        if (Quality is < 1 or > 100)
            throw new ArgumentOutOfRangeException(nameof(Quality), Quality, "Must be between 1 and 100.");
    }
}
