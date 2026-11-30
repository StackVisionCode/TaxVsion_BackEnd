using System.Text;
using BuildingBlocks.Platform;
using PdfSharp.Fonts;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Advanced;
using PdfSharp.Pdf.IO;
using TaxVision.Signature.Application.Abstractions.Sealing;
using TaxVision.Signature.Domain.Requests;
using TaxVision.Signature.Infrastructure.Sealing;

namespace TaxVision.Signature.Tests.Sealing;

/// <summary>
/// El sellado no conserva campos editables ni huérfanos: el formulario del original se aplana (su apariencia pasa al
/// contenido de la página) y se quita el <c>/AcroForm</c> con su <c>/XFA</c>.
/// </summary>
public sealed class AcroFormFlattenerTests : IDisposable
{
    private static readonly StampStyle Style = new(true, "MM/dd/yyyy", AutoFontMinPt: 6, AutoFontMaxPt: 12);
    private readonly ThrowawaySealer _seal = new();

    public AcroFormFlattenerTests()
    {
        if (GlobalFontSettings.FontResolver is null)
            GlobalFontSettings.FontResolver = new SealingFontResolver();
    }

    public void Dispose() => _seal.Dispose();

    [Fact]
    public void Text_field_of_the_original_is_not_editable_after_sealing()
    {
        var sealedPdf = Seal(new PdfSharpSealingEngine(new FixedPlatformSettings()));

        using var pdf = Open(sealedPdf);
        Assert.False(pdf.Internals.Catalog.Elements.ContainsKey("/AcroForm"));
        Assert.Empty(Widgets(pdf));
    }

    [Fact]
    public void Sealed_pdf_with_certificate_has_no_orphan_widgets()
    {
        var sealedPdf = Seal(new PdfSharpSealingEngine(new FixedPlatformSettings(), _seal.Sealer));

        using var pdf = Open(sealedPdf);
        var fields = pdf.Internals.Catalog.Elements.GetDictionary("/AcroForm")!.Elements.GetArray("/Fields")!;
        var fieldNames = Enumerable
            .Range(0, fields.Elements.Count)
            .Select(i => fields.Elements.GetDictionary(i)!.Elements.GetString("/T"))
            .ToList();
        Assert.Equal(["DigitalSeal"], fieldNames);
        Assert.DoesNotContain(Widgets(pdf), widget => widget.Elements.GetName("/FT") == "/Tx");
    }

    [Fact]
    public void Filled_values_stay_visible_after_flattening()
    {
        var sealedPdf = Seal(new PdfSharpSealingEngine(new FixedPlatformSettings()));

        using var pdf = Open(sealedPdf);
        var page = pdf.Pages[0];
        var xobjects = page.Elements.GetDictionary("/Resources")!.Elements.GetDictionary("/XObject")!;
        var flattened = xobjects.Elements.GetDictionary("/FlatField0")!;
        Assert.Contains($"({FormPdf.FieldValue})", Encoding.Latin1.GetString(flattened.Stream!.UnfilteredValue));
        Assert.Contains("/FlatField0 Do", PageContent(page));
    }

    [Fact]
    public void Xfa_entry_is_removed()
    {
        var sealedPdf = Seal(new PdfSharpSealingEngine(new FixedPlatformSettings()));

        Assert.DoesNotContain("/XFA", Encoding.Latin1.GetString(sealedPdf));
    }

    [Fact]
    public void Pdf_without_a_form_is_untouched()
    {
        using var document = new PdfDocument();
        document.AddPage();

        Assert.Equal(0, AcroFormFlattener.Flatten(document));
        Assert.False(document.Pages[0].Elements.ContainsKey("/Annots"));
    }

    [Fact]
    public void Signature_validates_on_a_flattened_form()
    {
        var sealedPdf = Seal(new PdfSharpSealingEngine(new FixedPlatformSettings(), _seal.Sealer));

        var signed = new SignedPdfInspector(sealedPdf);
        Assert.True(signed.VerifiesOver(signed.SignedBytes, _seal.CertificateDer));
    }

    // ------------------------------------------------------------------

    private static byte[] Seal(PdfSharpSealingEngine engine) =>
        engine
            .Seal(
                new SealingRequest(
                    FormPdf.WithFilledTextField(),
                    [],
                    new string('a', 64),
                    "footer",
                    Style,
                    FooterMode.None
                )
            )
            .SealedPdfBytes;

    private static PdfDocument Open(byte[] bytes) =>
        PdfReader.Open(new MemoryStream(bytes), PdfDocumentOpenMode.Import);

    private static List<PdfDictionary> Widgets(PdfDocument pdf) =>
        pdf
            .Pages.Cast<PdfPage>()
            .SelectMany(page =>
            {
                var annots = page.Elements.GetArray("/Annots");
                return annots is null
                    ? []
                    : Enumerable.Range(0, annots.Elements.Count).Select(i => annots.Elements.GetDictionary(i)!);
            })
            .Where(annot => annot.Elements.GetName("/Subtype") == "/Widget")
            .ToList();

    private static string PageContent(PdfPage page) =>
        string.Concat(
            page.Contents.Elements.Select(item =>
                item is PdfReference { Value: PdfDictionary content } && content.Stream is not null
                    ? Encoding.Latin1.GetString(content.Stream.UnfilteredValue)
                    : string.Empty
            )
        );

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
