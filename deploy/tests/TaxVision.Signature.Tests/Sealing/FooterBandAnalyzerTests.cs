using PdfSharp.Drawing;
using PdfSharp.Fonts;
using PdfSharp.Pdf;
using TaxVision.Signature.Infrastructure.Sealing;
using TaxVision.Signature.Infrastructure.Sealing.Footer;
using TaxVision.Signature.Infrastructure.Sealing.Geometry;

namespace TaxVision.Signature.Tests.Sealing;

/// <summary>La salvaguarda mira la franja del pie (16 a 29 pt de la página visible) antes de dibujar.</summary>
public sealed class FooterBandAnalyzerTests
{
    public FooterBandAnalyzerTests()
    {
        if (GlobalFontSettings.FontResolver is null)
            GlobalFontSettings.FontResolver = new SealingFontResolver();
    }

    [Fact]
    public void Text_in_the_band_is_content()
    {
        Assert.True(Occupied(TestPages.Letter(TestPages.TextAt(300, 22))));
    }

    [Fact]
    public void Image_in_the_band_is_content()
    {
        var png = TestPages.Png();
        Assert.True(
            Occupied(
                TestPages.Letter(gfx =>
                {
                    using var image = XImage.FromStream(new MemoryStream(png));
                    gfx.DrawImage(image, 200, 792 - 25, 20, 10);
                })
            )
        );
    }

    [Fact]
    public void Stroke_or_fill_in_the_band_is_content()
    {
        Assert.True(Occupied(TestPages.Letter(gfx => gfx.DrawLine(XPens.Black, 100, 792 - 20, 300, 792 - 20))));
        Assert.True(
            Occupied(TestPages.Letter(gfx => gfx.DrawRectangle(XBrushes.Gray, new XRect(400, 792 - 28, 10, 6))))
        );
    }

    [Fact]
    public void Form_field_touching_the_band_is_content()
    {
        var field = TestPages.Pdf(new TestPages.Spec(Shape: page => AddAnnotation(page, "/Widget", 100, 10, 200, 20)));
        var link = TestPages.Pdf(new TestPages.Spec(Shape: page => AddAnnotation(page, "/Link", 100, 10, 200, 20)));

        Assert.True(Occupied(field));
        Assert.False(Occupied(link));
    }

    [Fact]
    public void Background_covering_the_page_is_not_content()
    {
        Assert.False(Occupied(TestPages.Letter(gfx => gfx.DrawRectangle(XBrushes.White, new XRect(0, 0, 612, 792)))));
    }

    [Fact]
    public void Content_above_the_band_is_ignored()
    {
        Assert.False(
            Occupied(
                TestPages.Letter(gfx =>
                {
                    TestPages.TextAt(36, 40)(gfx);
                    gfx.DrawLine(XPens.Black, 36, 792 - 36, 576, 792 - 36);
                })
            )
        );
        // Por debajo de la franja (0 a 16 pt) tampoco cuenta.
        Assert.False(Occupied(TestPages.Letter(gfx => gfx.DrawLine(XPens.Black, 36, 792 - 8, 576, 792 - 8))));
    }

    [Fact]
    public void Unreadable_page_counts_as_occupied()
    {
        // Un XObject que no existe: no se sabe qué dibuja ni dónde.
        var pdf = TestPages.Pdf(
            new TestPages.Spec(Shape: page => SetContent(page, "q 1 0 0 1 0 400 cm /Missing Do Q"))
        );

        Assert.True(Occupied(pdf));
    }

    [Fact]
    public void Operator_limit_counts_as_occupied()
    {
        var pdf = TestPages.Letter(gfx =>
        {
            for (var i = 0; i < 20; i++)
                gfx.DrawLine(XPens.Black, 36, 100 + i, 576, 100 + i);
        });

        Assert.False(Occupied(pdf));
        Assert.True(Occupied(pdf, operatorLimit: 10));
    }

    [Fact]
    public void Rotated_page_is_analysed_as_it_is_viewed()
    {
        // /Rotate 90: el borde inferior visible es el borde derecho del PDF (x = 612).
        var nearRightEdge = TestPages.Pdf(
            new TestPages.Spec(
                Shape: page => page.Rotate = 90,
                Draw: gfx => gfx.DrawLine(XPens.Black, 588, 300, 588, 500)
            )
        );
        var nearPdfBottom = TestPages.Pdf(
            new TestPages.Spec(Shape: page => page.Rotate = 90, Draw: TestPages.TextAt(100, 22))
        );

        Assert.True(Occupied(nearRightEdge));
        Assert.False(Occupied(nearPdfBottom));
    }

    // ------------------------------------------------------------------

    private static bool Occupied(byte[] pdf, int operatorLimit = FooterBandAnalyzer.DefaultOperatorLimit)
    {
        using var document = TestPages.Open(pdf);
        var page = document.Pages[0];
        return FooterBandAnalyzer.IsOccupied(page, VisiblePage.From(page), operatorLimit);
    }

    private static void AddAnnotation(PdfPage page, string subtype, double x1, double y1, double x2, double y2)
    {
        var annotation = new PdfDictionary(page.Owner);
        page.Owner.Internals.AddObject(annotation);
        annotation.Elements["/Type"] = new PdfName("/Annot");
        annotation.Elements["/Subtype"] = new PdfName(subtype);
        annotation.Elements["/Rect"] = new PdfRectangle(new XPoint(x1, y1), new XPoint(x2, y2));
        var annotations = new PdfArray(page.Owner);
        annotations.Elements.Add(annotation.Reference!);
        page.Elements["/Annots"] = annotations;
    }

    private static void SetContent(PdfPage page, string operators)
    {
        var stream = new PdfDictionary(page.Owner);
        page.Owner.Internals.AddObject(stream);
        stream.CreateStream(System.Text.Encoding.ASCII.GetBytes(operators));
        page.Elements["/Contents"] = stream.Reference!;
    }
}
