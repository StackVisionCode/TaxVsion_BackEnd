namespace BuildingBlocks.Imaging;

/// <summary>
/// Imagen ya re-codificada a WebP, sin EXIF/XMP/GPS/ICC y con su proporción original. <paramref name="Sha256"/> es
/// el hash hexadecimal en minúsculas de <paramref name="Content"/>.
/// </summary>
public sealed record NormalizedImage(byte[] Content, string ContentType, int Width, int Height, string Sha256);
