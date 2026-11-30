using System.Text;
using BuildingBlocks.Imaging;
using BuildingBlocks.Results;
using SkiaSharp;
using Xunit;
using static TaxVision.BuildingBlocks.Tests.Imaging.AvatarTestImages;

namespace TaxVision.BuildingBlocks.Tests.Imaging;

/// <summary>Normalizador sin recorte (foto del vehículo): proporción, lado mayor, metadatos y guardas.</summary>
public sealed class BoundedImageNormalizerTests
{
    private static readonly HashSet<string> AllowedWebpChunks = ["VP8 ", "VP8L", "VP8X", "ALPH"];

    private readonly BoundedImageNormalizer _normalizer = new();

    [Theory]
    [InlineData(SKEncodedImageFormat.Jpeg)]
    [InlineData(SKEncodedImageFormat.Png)]
    [InlineData(SKEncodedImageFormat.Webp)]
    public void Output_is_webp_with_the_long_side_capped_and_the_ratio_kept(SKEncodedImageFormat format)
    {
        using var source = PhotoLike(3200, 1800);

        var image = AssertSuccess(_normalizer.Normalize(Encode(source, format)));

        Assert.Equal(BoundedImageNormalizer.OutputContentType, image.ContentType);
        Assert.Equal(1280, image.Width);
        Assert.Equal(720, image.Height);
        AssertCleanWebp(image.Content, 1280, 720);
    }

    [Fact]
    public void Output_carries_no_exif_gps_or_icc()
    {
        using var source = Quadrants(600);
        var jpeg = WithExif(Encode(source, SKEncodedImageFormat.Jpeg, 95), orientation: 1);
        Assert.True(Contains(jpeg, GpsLatitudeSeconds));

        var image = AssertSuccess(_normalizer.Normalize(jpeg));

        Assert.False(Contains(image.Content, "Exif"u8.ToArray()));
        Assert.False(Contains(image.Content, Encoding.ASCII.GetBytes(ExifSecret)));
        Assert.False(Contains(image.Content, GpsLatitudeSeconds));
        Assert.DoesNotContain("ICCP", RiffChunkTypes(image.Content));
    }

    [Fact]
    public void Exif_orientation_is_applied()
    {
        using var source = PhotoLike(800, 400);
        var jpeg = WithExif(Encode(source, SKEncodedImageFormat.Jpeg, 95), orientation: 6);

        var image = AssertSuccess(_normalizer.Normalize(jpeg));

        Assert.Equal(400, image.Width);
        Assert.Equal(800, image.Height);
    }

    [Fact]
    public void Small_images_are_not_upscaled()
    {
        using var source = PhotoLike(640, 300);

        var image = AssertSuccess(_normalizer.Normalize(Encode(source, SKEncodedImageFormat.Png)));

        Assert.Equal(640, image.Width);
        Assert.Equal(300, image.Height);
    }

    [Fact]
    public void Rejects_by_declared_dimensions_before_decoding()
    {
        var result = _normalizer.Normalize(PngHeaderClaiming(20_000, 20_000));

        AssertFailure(BoundedImageErrors.TooManyPixelsCode, result);
        Assert.Equal(40_000_000L, result.Error.Params!["maxPixels"]);
    }

    [Fact]
    public void Rejects_animated() =>
        AssertFailure(BoundedImageErrors.AnimatedCode, _normalizer.Normalize(AnimatedWebp(300, 3)));

    [Fact]
    public void Rejects_heic_svg_and_text_as_unsupported()
    {
        AssertFailure(BoundedImageErrors.UnsupportedFormatCode, _normalizer.Normalize(HeicHeader()));
        AssertFailure(BoundedImageErrors.UnsupportedFormatCode, _normalizer.Normalize(Svg()));
        AssertFailure(BoundedImageErrors.UnsupportedFormatCode, _normalizer.Normalize("plain text"u8.ToArray()));
    }

    [Fact]
    public void Rejects_truncated_as_corrupt()
    {
        using var source = PhotoLike(800, 600);
        var jpeg = Encode(source, SKEncodedImageFormat.Jpeg);

        AssertFailure(BoundedImageErrors.CorruptCode, _normalizer.Normalize(jpeg.AsSpan(0, jpeg.Length / 3)));
    }

    [Fact]
    public void Rejects_a_short_side_under_the_minimum_with_its_limit()
    {
        using var source = PhotoLike(800, 150);

        var result = _normalizer.Normalize(Encode(source, SKEncodedImageFormat.Png));

        AssertFailure(BoundedImageErrors.TooSmallCode, result);
        Assert.Equal(200, result.Error.Params!["minSide"]);
    }

    [Fact]
    public async Task Rejects_an_input_over_the_byte_limit_with_its_limit()
    {
        var normalizer = new BoundedImageNormalizer(new BoundedImageOptions { MaxInputBytes = 1024 });

        var result = await normalizer.NormalizeAsync(new MemoryStream(new byte[2048]));

        AssertFailure(BoundedImageErrors.TooLargeCode, result);
        Assert.Equal(1024L, result.Error.Params!["maxBytes"]);
    }

    [Fact]
    public void Registration_is_a_singleton_limited_in_concurrency()
    {
        var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection();

        services.AddBoundedImageNormalizer();

        var registration = Assert.Single(services, d => d.ServiceType == typeof(IBoundedImageNormalizer));
        Assert.IsType<ConcurrencyLimitedBoundedImageNormalizer>(registration.ImplementationInstance);
    }

    private static NormalizedImage AssertSuccess(Result<NormalizedImage> result)
    {
        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : string.Empty);
        return result.Value;
    }

    private static void AssertFailure(string code, Result<NormalizedImage> result)
    {
        Assert.True(result.IsFailure, "Expected failure but normalization succeeded.");
        Assert.Equal(code, result.Error.Code);
    }

    private static void AssertCleanWebp(byte[] content, int width, int height)
    {
        Assert.Equal("RIFF"u8.ToArray(), content[..4]);
        Assert.Equal("WEBP"u8.ToArray(), content[8..12]);
        Assert.All(RiffChunkTypes(content), type => Assert.Contains(type, AllowedWebpChunks));
        using var codec = SKCodec.Create(new SKMemoryStream(content));
        Assert.Equal(width, codec.Info.Width);
        Assert.Equal(height, codec.Info.Height);
    }

    private static bool Contains(byte[] haystack, byte[] needle) => haystack.AsSpan().IndexOf(needle) >= 0;
}
