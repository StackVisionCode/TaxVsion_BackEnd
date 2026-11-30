using BuildingBlocks.Results;

namespace BuildingBlocks.Imaging;

/// <summary>Errores del normalizador sin recorte. Los límites viajan en <c>params</c> para el texto del cliente.</summary>
public static class BoundedImageErrors
{
    public const string EmptyCode = "Image.Empty";
    public const string TooLargeCode = "Image.TooLarge";
    public const string UnsupportedFormatCode = "Image.UnsupportedFormat";
    public const string AnimatedCode = "Image.Animated";
    public const string TooManyPixelsCode = "Image.TooManyPixels";
    public const string TooSmallCode = "Image.TooSmall";
    public const string CorruptCode = "Image.Corrupt";

    public static readonly Error Empty = new(EmptyCode, "The image file is empty.");

    public static Error TooLarge(long maxBytes) =>
        new Error(TooLargeCode, "The image file exceeds the maximum upload size.").WithParams(("maxBytes", maxBytes));

    public static readonly Error UnsupportedFormat = new(
        UnsupportedFormatCode,
        "Only JPEG, PNG and WebP images are supported."
    );

    public static readonly Error Animated = new(AnimatedCode, "Animated images are not supported.");

    public static Error TooManyPixels(long maxPixels, int maxSide) =>
        new Error(TooManyPixelsCode, "The image dimensions are too large.").WithParams(
            ("maxPixels", maxPixels),
            ("maxSide", maxSide)
        );

    public static Error TooSmall(int minSide) =>
        new Error(TooSmallCode, "The image is too small.").WithParams(("minSide", minSide));

    public static readonly Error Corrupt = new(CorruptCode, "The image file is damaged or incomplete.");
}
