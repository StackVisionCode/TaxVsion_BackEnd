using System.Security.Cryptography;
using BuildingBlocks.Results;
using SkiaSharp;

namespace BuildingBlocks.Imaging;

/// <summary>
/// Normalizador sin recorte con SkiaSharp. Mismas guardas que <see cref="AvatarImageNormalizer"/> (que no cambia):
/// tamaño en bytes → encabezado (formato real, dimensiones, animación) → decodificación → orientación EXIF →
/// reducción del lado mayor → WebP sin metadatos. Sin estado: seguro como singleton.
/// </summary>
public sealed class BoundedImageNormalizer : IBoundedImageNormalizer
{
    public const string OutputContentType = "image/webp";

    private readonly BoundedImageOptions _options;

    public BoundedImageNormalizer(BoundedImageOptions? options = null)
    {
        _options = options ?? new BoundedImageOptions();
        _options.Validate();
    }

    public async Task<Result<NormalizedImage>> NormalizeAsync(
        Stream input,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(input);

        var buffer = await AvatarImageNormalizer.ReadBoundedAsync(input, _options.MaxInputBytes, cancellationToken);
        return buffer is null
            ? Result.Failure<NormalizedImage>(BoundedImageErrors.TooLarge(_options.MaxInputBytes))
            : Normalize(buffer);
    }

    public Result<NormalizedImage> Normalize(ReadOnlySpan<byte> input)
    {
        if (input.IsEmpty)
            return Result.Failure<NormalizedImage>(BoundedImageErrors.Empty);
        if (input.Length > _options.MaxInputBytes)
            return Result.Failure<NormalizedImage>(BoundedImageErrors.TooLarge(_options.MaxInputBytes));

        using var data = SKData.CreateCopy(input);
        // El codec solo lee el encabezado: todavía no se decodificó ningún píxel.
        using var codec = SKCodec.Create(new SKMemoryStream(data), out var createResult);
        if (codec is null)
            return Result.Failure<NormalizedImage>(
                createResult == SKCodecResult.Unimplemented
                    ? BoundedImageErrors.UnsupportedFormat
                    : BoundedImageErrors.Corrupt
            );

        var rejected = CheckHeader(codec, input);
        if (rejected is not null)
            return Result.Failure<NormalizedImage>(rejected);

        using var decoded = Decode(codec);
        if (decoded is null)
            return Result.Failure<NormalizedImage>(BoundedImageErrors.Corrupt);

        using var oriented = ApplyOrigin(decoded, codec.EncodedOrigin);
        using var resized = Resize(oriented ?? decoded);
        var content = EncodeWebp(resized);
        return Result.Success(
            new NormalizedImage(
                content,
                OutputContentType,
                resized.Width,
                resized.Height,
                Convert.ToHexStringLower(SHA256.HashData(content))
            )
        );
    }

    // Formato por los bytes reales; dimensiones declaradas antes de reservar memoria.
    private Error? CheckHeader(SKCodec codec, ReadOnlySpan<byte> input)
    {
        if (
            codec.EncodedFormat
            is not (SKEncodedImageFormat.Jpeg or SKEncodedImageFormat.Png or SKEncodedImageFormat.Webp)
        )
            return BoundedImageErrors.UnsupportedFormat;
        var width = codec.Info.Width;
        var height = codec.Info.Height;
        if (width <= 0 || height <= 0)
            return BoundedImageErrors.Corrupt;
        if (width > _options.MaxSide || height > _options.MaxSide || (long)width * height > _options.MaxPixels)
            return BoundedImageErrors.TooManyPixels(_options.MaxPixels, _options.MaxSide);
        if (codec.FrameCount > 1 || AnimationSniffer.IsAnimated(input))
            return BoundedImageErrors.Animated;
        return Math.Min(width, height) < _options.MinSide ? BoundedImageErrors.TooSmall(_options.MinSide) : null;
    }

    /// <summary>Decodifica a RGBA sRGB. Si el codec sabe decodificar reducido y el lado mayor sigue cubriendo la
    /// salida, lo hace: menos memoria.</summary>
    private SKBitmap? Decode(SKCodec codec)
    {
        var size = codec.Info.Size;
        var longSide = Math.Max(size.Width, size.Height);
        if (longSide > _options.MaxOutputSide)
        {
            var scaled = codec.GetScaledDimensions((float)_options.MaxOutputSide / longSide);
            if (
                scaled.Width > 0
                && scaled.Height > 0
                && Math.Max(scaled.Width, scaled.Height) >= _options.MaxOutputSide
            )
                size = scaled;
        }

        var alpha = codec.Info.AlphaType == SKAlphaType.Opaque ? SKAlphaType.Opaque : SKAlphaType.Premul;
        var info = new SKImageInfo(size.Width, size.Height, SKColorType.Rgba8888, alpha, SKColorSpace.CreateSrgb());
        var bitmap = new SKBitmap(info);
        if (codec.GetPixels(info, bitmap.GetPixels()) != SKCodecResult.Success)
        {
            bitmap.Dispose();
            return null;
        }
        return bitmap;
    }

    /// <summary>Aplica la orientación EXIF (se pierde al re-codificar). Devuelve null si ya está derecha.</summary>
    private static SKBitmap? ApplyOrigin(SKBitmap source, SKEncodedOrigin origin)
    {
        if (origin is SKEncodedOrigin.TopLeft)
            return null;

        var swap =
            origin
            is SKEncodedOrigin.LeftTop
                or SKEncodedOrigin.RightTop
                or SKEncodedOrigin.RightBottom
                or SKEncodedOrigin.LeftBottom;
        var w = swap ? source.Height : source.Width;
        var h = swap ? source.Width : source.Height;
        var matrix = origin switch
        {
            SKEncodedOrigin.TopRight => new SKMatrix(-1, 0, w, 0, 1, 0, 0, 0, 1),
            SKEncodedOrigin.BottomRight => new SKMatrix(-1, 0, w, 0, -1, h, 0, 0, 1),
            SKEncodedOrigin.BottomLeft => new SKMatrix(1, 0, 0, 0, -1, h, 0, 0, 1),
            SKEncodedOrigin.LeftTop => new SKMatrix(0, 1, 0, 1, 0, 0, 0, 0, 1),
            SKEncodedOrigin.RightTop => new SKMatrix(0, -1, w, 1, 0, 0, 0, 0, 1),
            SKEncodedOrigin.RightBottom => new SKMatrix(0, -1, w, -1, 0, h, 0, 0, 1),
            SKEncodedOrigin.LeftBottom => new SKMatrix(0, 1, 0, -1, 0, h, 0, 0, 1),
            _ => SKMatrix.Identity,
        };

        var target = new SKBitmap(new SKImageInfo(w, h, source.ColorType, source.AlphaType));
        using var canvas = new SKCanvas(target);
        canvas.Clear(SKColors.Transparent);
        canvas.SetMatrix(matrix);
        canvas.DrawBitmap(source, 0, 0);
        canvas.Flush();
        return target;
    }

    /// <summary>Lleva el lado mayor a MaxOutputSide sin agrandar ni recortar. Reducciones grandes: mitades primero
    /// (promedio 2×2) y Mitchell al final, contra el aliasing.</summary>
    private SKBitmap Resize(SKBitmap source)
    {
        var (width, height) = TargetSize(source.Width, source.Height);
        var current = source.Copy() ?? throw new InvalidOperationException("Could not copy the image.");

        var halving = new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None);
        while (current.Width >= width * 2 && current.Height >= height * 2)
        {
            var next = ResizeTo(current, (current.Width + 1) / 2, (current.Height + 1) / 2, halving);
            current.Dispose();
            current = next;
        }

        if (current.Width != width || current.Height != height)
        {
            var next = ResizeTo(current, width, height, new SKSamplingOptions(SKCubicResampler.Mitchell));
            current.Dispose();
            current = next;
        }
        return current;
    }

    private (int Width, int Height) TargetSize(int width, int height)
    {
        var longSide = Math.Max(width, height);
        if (longSide <= _options.MaxOutputSide)
            return (width, height);
        var scale = (double)_options.MaxOutputSide / longSide;
        return width >= height
            ? (_options.MaxOutputSide, Math.Max(1, (int)Math.Round(height * scale)))
            : (Math.Max(1, (int)Math.Round(width * scale)), _options.MaxOutputSide);
    }

    private static SKBitmap ResizeTo(SKBitmap source, int width, int height, SKSamplingOptions sampling) =>
        source.Resize(new SKImageInfo(width, height, source.ColorType, source.AlphaType), sampling)
        ?? throw new InvalidOperationException("Could not resize the image.");

    /// <summary>WebP con pérdida desde píxeles crudos: sin EXIF/XMP/GPS ni chunk ICCP.</summary>
    private byte[] EncodeWebp(SKBitmap bitmap)
    {
        using var pixmap = new SKPixmap(bitmap.Info.WithColorSpace(null), bitmap.GetPixels(), bitmap.RowBytes);
        using var encoded =
            pixmap.Encode(new SKWebpEncoderOptions(SKWebpEncoderCompression.Lossy, _options.Quality))
            ?? throw new InvalidOperationException("Could not encode the image as WebP.");
        return encoded.ToArray();
    }
}
