using System.Text.RegularExpressions;
using PdfSharp.Drawing;
using PdfSharp.Fonts;
using PdfSharp.Pdf;
using TaxVision.Signature.Application.Abstractions.Delivery;
using TaxVision.Signature.Application.Abstractions.Sealing;
using TaxVision.Signature.Infrastructure.Sealing;

namespace TaxVision.Signature.Tests.Sealing;

/// <summary>La copia parcial pone su banda arriba y su pie abajo de la página visible; su contenido no cambia.</summary>
public sealed partial class PdfSharpPartialCopyRendererTests
{
    public PdfSharpPartialCopyRendererTests()
    {
        if (GlobalFontSettings.FontResolver is null)
            GlobalFontSettings.FontResolver = new SealingFontResolver();
    }

    [Fact]
    public void Banner_and_footer_follow_the_page_rotation()
    {
        var marks = Render(TestPages.Pdf(new TestPages.Spec(Shape: page => page.Rotate = 90)));

        // /Rotate 90: lo que se ve en horizontal corre hacia +y en el PDF.
        Assert.NotEmpty(marks.Texts);
        Assert.All(
            marks.Texts,
            text =>
            {
                Assert.Equal(0, Math.Round(text.DirectionX, 6));
                Assert.True(text.DirectionY > 0);
            }
        );
        // Banda cerca del borde superior visible (x pequeño), pie cerca del inferior visible (x cerca de 612).
        Assert.Contains(marks.Texts, text => text.X < 40);
        Assert.Contains(marks.Texts, text => text.X > 572);
    }

    [Fact]
    public void Banner_and_footer_stay_inside_the_crop_box()
    {
        var marks = Render(
            TestPages.Pdf(
                new TestPages.Spec(Shape: page =>
                    page.CropBox = new PdfRectangle(new XPoint(36, 36), new XPoint(576, 756))
                )
            )
        );

        Assert.All(marks.Texts, text => Assert.InRange(text.Y, 36, 756));
        Assert.All(marks.Texts, text => Assert.InRange(text.X, 36, 576));
        Assert.All(marks.PathPoints, point => Assert.InRange(point.Y, 36, 756));
        Assert.All(marks.PathPoints, point => Assert.InRange(point.X, 36, 576));
    }

    [Fact]
    public void Partial_copy_prints_no_hash()
    {
        var result = new PdfSharpPartialCopyRenderer().Render(Request(TestPages.Letter()));

        var text = PdfText.Of(result.PdfBytes);
        Assert.DoesNotContain("SHA-256", text);
        Assert.DoesNotMatch(LongHex(), text);
    }

    private static PageMarks Render(byte[] pdf)
    {
        var result = new PdfSharpPartialCopyRenderer().Render(Request(pdf));
        using var document = TestPages.Open(result.PdfBytes);
        return PageMarks.Of(document.Pages[0]);
    }

    private static PartialCopyRequest Request(byte[] pdf) =>
        new(
            pdf,
            [],
            [
                new PartialCopySignerStatus("Ana Maria Perez", PartialCopySignerState.Signed, DateTime.UtcNow),
                new PartialCopySignerStatus("Luis Gomez", PartialCopySignerState.Pending, null),
            ],
            "Ana Maria Perez",
            "Engagement letter",
            SendSealedToSigners: true,
            new StampStyle(true, "MM/dd/yyyy", 6, 12)
        );

    [GeneratedRegex("[0-9a-f]{12}")]
    private static partial Regex LongHex();
}
