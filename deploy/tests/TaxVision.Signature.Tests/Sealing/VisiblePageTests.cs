using TaxVision.Signature.Infrastructure.Sealing.Geometry;

namespace TaxVision.Signature.Tests.Sealing;

/// <summary>La página visible es la que muestra el lector: CropBox recortado al MediaBox y /Rotate aplicado.</summary>
public sealed class VisiblePageTests
{
    private static readonly PdfBox Letter = new(0, 0, 612, 792);

    [Fact]
    public void Visible_page_is_the_crop_box_clipped_to_the_media_box()
    {
        var cropped = VisiblePage.Of(Letter, new PdfBox(-10, 36, 700, 756), rotate: 0);
        var withoutCrop = VisiblePage.Of(Letter, null, rotate: 0);

        Assert.Equal(new PdfBox(0, 36, 612, 756), cropped.Box);
        Assert.Equal(Letter, withoutCrop.Box);
        Assert.Equal(612, cropped.Width);
        Assert.Equal(720, cropped.Height);
    }

    [Theory]
    [InlineData(90, 90)]
    [InlineData(270, 270)]
    [InlineData(-90, 270)]
    [InlineData(450, 90)]
    public void Rotated_page_swaps_width_and_height(int rotate, int normalized)
    {
        var page = VisiblePage.Of(Letter, null, rotate);

        Assert.Equal(normalized, page.Rotate);
        Assert.Equal(792, page.Width);
        Assert.Equal(612, page.Height);
    }

    [Theory]
    [InlineData(0, 36, 36)]
    [InlineData(90, 576, 36)]
    [InlineData(180, 576, 756)]
    [InlineData(270, 36, 756)]
    public void Point_on_the_visible_page_maps_back_to_pdf_coordinates(int rotate, double cornerX, double cornerY)
    {
        var page = VisiblePage.Of(Letter, new PdfBox(36, 36, 576, 756), rotate);

        // La esquina inferior izquierda de lo que se ve, en coordenadas PDF.
        Assert.Equal((cornerX, cornerY), page.ToPdf(0, 0));
        var back = page.FromPdf(page.ToPdf(100, 20).X, page.ToPdf(100, 20).Y);
        Assert.Equal(100, back.X, 6);
        Assert.Equal(20, back.Y, 6);
    }
}
