using System.Text;
using PdfSharp.Pdf;

namespace TaxVision.Signature.Tests.Sealing;

/// <summary>
/// PDF con un formulario como los oficiales: un campo de texto relleno con su apariencia, el <c>/AcroForm</c> en
/// línea en el catálogo y una entrada <c>/XFA</c>.
/// </summary>
public static class FormPdf
{
    public const string FieldValue = "John Smith";

    public static byte[] WithFilledTextField()
    {
        using var document = new PdfDocument();
        var page = document.AddPage();

        var appearance = Appearance(document);
        var widget = new PdfDictionary(document);
        widget.Elements.SetName("/Type", "/Annot");
        widget.Elements.SetName("/Subtype", "/Widget");
        widget.Elements.SetName("/FT", "/Tx");
        widget.Elements["/T"] = new PdfString("TaxpayerName");
        widget.Elements["/V"] = new PdfString(FieldValue);
        widget.Elements["/Rect"] = Numbers(document, 100, 700, 300, 720);
        var appearances = new PdfDictionary(document);
        appearances.Elements["/N"] = appearance.Reference;
        widget.Elements["/AP"] = appearances;
        document.Internals.AddObject(widget);
        page.Elements["/Annots"] = new PdfArray(document, widget.Reference!);

        var acroForm = new PdfDictionary(document);
        acroForm.Elements["/Fields"] = new PdfArray(document, widget.Reference!);
        acroForm.Elements["/XFA"] = new PdfString("<xdp:xdp/>");
        document.Internals.Catalog.Elements["/AcroForm"] = acroForm;

        using var output = new MemoryStream();
        document.Save(output, closeStream: false);
        return output.ToArray();
    }

    private static PdfDictionary Appearance(PdfDocument document)
    {
        var font = new PdfDictionary(document);
        font.Elements.SetName("/Type", "/Font");
        font.Elements.SetName("/Subtype", "/Type1");
        font.Elements.SetName("/BaseFont", "/Helvetica");
        var fonts = new PdfDictionary(document);
        fonts.Elements["/Helv"] = font;
        var resources = new PdfDictionary(document);
        resources.Elements["/Font"] = fonts;

        var appearance = new PdfDictionary(document);
        appearance.Elements.SetName("/Type", "/XObject");
        appearance.Elements.SetName("/Subtype", "/Form");
        appearance.Elements["/BBox"] = Numbers(document, 0, 0, 200, 20);
        appearance.Elements["/Resources"] = resources;
        appearance.CreateStream(Encoding.ASCII.GetBytes($"BT /Helv 10 Tf 2 6 Td ({FieldValue}) Tj ET"));
        document.Internals.AddObject(appearance);
        return appearance;
    }

    private static PdfArray Numbers(PdfDocument document, params double[] values) =>
        new(document, values.Select(value => (PdfItem)new PdfReal(value)).ToArray());
}
