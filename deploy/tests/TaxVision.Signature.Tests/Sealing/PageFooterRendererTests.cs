using BuildingBlocks.Platform;
using PdfSharp.Drawing;
using PdfSharp.Fonts;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Content;
using PdfSharp.Pdf.Content.Objects;
using TaxVision.Signature.Application.Abstractions.Sealing;
using TaxVision.Signature.Domain.Requests;
using TaxVision.Signature.Infrastructure.Sealing;

namespace TaxVision.Signature.Tests.Sealing;

/// <summary>
/// El pie compacto que deja el motor real: una línea a 20 pt de la página visible, márgenes de 36 pt, sin regla,
/// y nunca sobre contenido. Se leen los operadores de la página sellada.
/// </summary>
public sealed class PageFooterRendererTests
{
    private const string Hash = "5727c450e597494e6edc571e32814a9ec4f191bc52a259d4600d35c3538e2a4c";

    public PageFooterRendererTests()
    {
        if (GlobalFontSettings.FontResolver is null)
            GlobalFontSettings.FontResolver = new SealingFontResolver();
    }

    [Fact]
    public void Compact_footer_is_one_text_line_with_its_baseline_at_20pt()
    {
        var texts = Marks(Seal(TestPages.Letter()).Pdf).Texts;

        Assert.NotEmpty(texts);
        Assert.All(texts, text => Assert.Equal(20, text.Y, 2));
        Assert.All(texts, text => Assert.Equal(6.5, text.FontSize, 2));
    }

    [Fact]
    public void Footer_starts_36pt_from_the_left_and_page_number_ends_36pt_from_the_right()
    {
        var sealedPdf = Seal(TestPages.Letter()).Pdf;
        var texts = Marks(sealedPdf).Texts;

        Assert.Equal(36, texts.Min(text => text.X), 2);
        Assert.Equal(612 - 36 - PageLabelWidth("Page 1 / 1"), texts.Max(text => text.X), 1);
        Assert.Contains("Original SHA-256", PdfText.Of(sealedPdf));
        Assert.Contains(
            "TaxOffix • Completed 2026-11-27 18:37 UTC • Original SHA-256",
            PdfText.Of(sealedPdf).ReplaceLineEndings("")
        );
        Assert.Contains("5727 c450 e597…", PdfText.Of(sealedPdf));
    }

    [Fact]
    public void Footer_draws_no_separator_rule()
    {
        var marks = Marks(Seal(TestPages.Letter()).Pdf);

        Assert.Empty(marks.PathPoints);
        Assert.Equal(0, marks.PaintOperators);
    }

    [Fact]
    public void Footer_is_placed_inside_the_crop_box()
    {
        var pdf = TestPages.Pdf(
            new TestPages.Spec(Shape: page => page.CropBox = new PdfRectangle(new XPoint(36, 36), new XPoint(576, 756)))
        );

        var texts = Marks(Seal(pdf).Pdf).Texts;

        Assert.All(texts, text => Assert.Equal(36 + 20, text.Y, 2));
        Assert.Equal(36 + 36, texts.Min(text => text.X), 2);
        Assert.Equal(576 - 36 - PageLabelWidth("Page 1 / 1"), texts.Max(text => text.X), 1);
    }

    [Theory]
    [InlineData(90)]
    [InlineData(180)]
    [InlineData(270)]
    public void Footer_follows_the_page_rotation(int rotate)
    {
        var pdf = TestPages.Pdf(new TestPages.Spec(Shape: page => page.Rotate = rotate));

        var texts = Marks(Seal(pdf).Pdf).Texts;

        // La línea base, en coordenadas PDF, según el borde inferior visible; el texto corre a lo largo de él.
        var (baseX, baseY, dirX, dirY) = rotate switch
        {
            90 => (612 - 20.0, double.NaN, 0.0, 1.0),
            180 => (double.NaN, 792 - 20.0, -1.0, 0.0),
            _ => (20.0, double.NaN, 0.0, -1.0),
        };
        Assert.NotEmpty(texts);
        Assert.All(
            texts,
            text =>
            {
                if (!double.IsNaN(baseX))
                    Assert.Equal(baseX, text.X, 2);
                if (!double.IsNaN(baseY))
                    Assert.Equal(baseY, text.Y, 2);
                Assert.Equal(dirX, Math.Sign(Math.Round(text.DirectionX, 6)));
                Assert.Equal(dirY, Math.Sign(Math.Round(text.DirectionY, 6)));
            }
        );
    }

    [Fact]
    public void Landscape_page_uses_its_own_width()
    {
        var pdf = TestPages.Pdf(
            new TestPages.Spec(Shape: page =>
            {
                page.Width = XUnit.FromPoint(792);
                page.Height = XUnit.FromPoint(612);
            })
        );

        var texts = Marks(Seal(pdf).Pdf).Texts;

        Assert.Equal(792 - 36 - PageLabelWidth("Page 1 / 1"), texts.Max(text => text.X), 1);
    }

    [Fact]
    public void Page_number_counts_every_page()
    {
        var pdf = TestPages.Pdf(new(), new(Draw: TestPages.TextAt(300, 22)), new());

        using var document = TestPages.Open(Seal(pdf).Pdf);

        Assert.Contains("Page 1 / 3", PdfText.OfPage(document.Pages[0]));
        Assert.DoesNotContain("Page 2 / 3", PdfText.OfPage(document.Pages[1]));
        Assert.Contains("Page 3 / 3", PdfText.OfPage(document.Pages[2]));
    }

    [Fact]
    public void Each_page_of_a_mixed_document_gets_its_own_geometry()
    {
        var pdf = TestPages.Pdf(
            new(),
            new(Shape: page => page.Rotate = 90),
            new(Shape: page => page.CropBox = new PdfRectangle(new XPoint(36, 36), new XPoint(576, 756)))
        );

        using var document = TestPages.Open(Seal(pdf).Pdf);

        Assert.All(PageMarks.Of(document.Pages[0]).Texts, text => Assert.Equal(20, text.Y, 2));
        Assert.All(PageMarks.Of(document.Pages[1]).Texts, text => Assert.Equal(612 - 20, text.X, 2));
        Assert.All(PageMarks.Of(document.Pages[2]).Texts, text => Assert.Equal(56, text.Y, 2));
        Assert.All(document.Pages.Cast<PdfPage>(), page => Assert.NotEmpty(PageMarks.Of(page).Texts));
    }

    [Fact]
    public void Page_with_content_in_the_band_gets_no_footer_and_is_counted()
    {
        var pdf = TestPages.Pdf(new(Draw: TestPages.TextAt(300, 22)), new());

        var sealedDocument = Seal(pdf);
        using var document = TestPages.Open(sealedDocument.Pdf);

        Assert.Single(PageMarks.Of(document.Pages[0]).Texts);
        Assert.Contains("Page 2 / 2", PdfText.OfPage(document.Pages[1]));
        Assert.Equal(new FooterOutcome(FooterMode.Compact, 1, TotalPages: 2), sealedDocument.Footer);
    }

    [Fact]
    public void Fictitious_tax_form_page_with_its_own_footer_gets_no_footer()
    {
        // Pie propio de un formulario: identificación a la izquierda y número de página a la derecha, a 20 pt.
        var pdf = TestPages.Letter(gfx =>
        {
            TestPages.TextAt(36, 20, "Form 9999 (2025)  Cat. No. 00000X")(gfx);
            TestPages.TextAt(540, 20, "Page 2")(gfx);
        });

        var sealedDocument = Seal(pdf);

        Assert.Equal(2, Marks(sealedDocument.Pdf).Texts.Count);
        Assert.Equal(new FooterOutcome(FooterMode.Compact, 1, TotalPages: 1), sealedDocument.Footer);
    }

    [Fact]
    public void Stamped_field_inside_the_band_counts_as_content()
    {
        // Una fecha estampada en la franja (de 18 a 28 pt del borde inferior).
        var field = new SealedFieldRender(
            Page: 1,
            X: 0.4,
            Y: (792 - 28) / 792.0,
            Width: 0.2,
            Height: 10 / 792.0,
            Kind: SignatureFieldKind.Date,
            Label: null,
            SignerDisplayName: "Ana Maria Perez",
            SignedAtUtc: new DateTime(2026, 10, 4, 5, 23, 0, DateTimeKind.Utc)
        );

        var sealedDocument = Seal(TestPages.Letter(), [field]);

        Assert.Equal(new FooterOutcome(FooterMode.Compact, 1, TotalPages: 1), sealedDocument.Footer);
        Assert.DoesNotContain("Original SHA-256", PdfText.Of(sealedDocument.Pdf));
    }

    [Fact]
    public void Original_content_is_never_moved_or_covered()
    {
        var original = TestPages.Letter(gfx =>
        {
            TestPages.TextAt(36, 300)(gfx);
            gfx.DrawLine(XPens.Black, 36, 792 - 40, 576, 792 - 40);
        });

        var before = Operators(original);
        var after = Operators(Seal(original).Pdf);

        // Los operadores del original siguen ahí, seguidos y sin cambios; el pie no agrega rectángulos de fondo.
        var start = Enumerable
            .Range(0, after.Count - before.Count + 1)
            .FirstOrDefault(i => after.Skip(i).Take(before.Count).SequenceEqual(before), -1);
        Assert.True(start >= 0, "the original operators are not intact in the sealed page");
        Assert.Equal(
            before.Count(op => op.StartsWith("re ", StringComparison.Ordinal)),
            after.Count(op => op.StartsWith("re ", StringComparison.Ordinal))
        );
    }

    [Fact]
    public void Mode_none_draws_nothing_and_skips_the_analysis()
    {
        var original = TestPages.Letter(TestPages.TextAt(300, 22));

        var sealedDocument = Seal(original, mode: FooterMode.None);

        Assert.Equal(Operators(original), Operators(sealedDocument.Pdf));
        Assert.Equal(new FooterOutcome(FooterMode.None, 0), sealedDocument.Footer);
    }

    // ------------------------------------------------------------------

    private sealed record Sealed(byte[] Pdf, FooterOutcome? Footer);

    private static Sealed Seal(
        byte[] pdf,
        IReadOnlyList<SealedFieldRender>? fields = null,
        FooterMode mode = FooterMode.Compact
    )
    {
        var engine = new PdfSharpSealingEngine(new FixedPlatformSettings());
        var result = engine.Seal(
            new SealingRequest(
                pdf,
                fields ?? [],
                Hash,
                "Completed 2026-11-27 18:37 UTC",
                new StampStyle(true, "MM/dd/yyyy", 6, 12),
                mode
            )
        );
        return new Sealed(result.SealedPdfBytes, result.Footer);
    }

    private static PageMarks Marks(byte[] pdf)
    {
        using var document = TestPages.Open(pdf);
        return PageMarks.Of(document.Pages[0]);
    }

    private static List<string> Operators(byte[] pdf)
    {
        using var document = TestPages.Open(pdf);
        var operators = new List<string>();
        Collect(ContentReader.ReadContent(document.Pages[0]), operators);
        return operators;
    }

    private static void Collect(CSequence sequence, List<string> into)
    {
        foreach (var item in sequence)
        {
            if (item is COperator op)
                into.Add(op.Name + " " + string.Join(" ", op.Operands.Select(operand => operand.ToString())));
            else if (item is CSequence nested)
                Collect(nested, into);
        }
    }

    private static double PageLabelWidth(string label)
    {
        var gfx = XGraphics.CreateMeasureContext(new XSize(612, 792), XGraphicsUnit.Point, XPageDirection.Downwards);
        return gfx.MeasureString(label, new XFont("Helvetica", 6.5, XFontStyleEx.Regular)).Width;
    }

    private sealed class FixedPlatformSettings : IPlatformSettings
    {
        public PlatformSettingsSnapshot Current { get; } =
            new(
                1,
                "TaxOffix",
                "TaxOffix LLC",
                "taxoffix.io",
                "api.taxoffix.io",
                "support@taxoffix.io",
                "billing@taxoffix.io"
            );
    }
}
