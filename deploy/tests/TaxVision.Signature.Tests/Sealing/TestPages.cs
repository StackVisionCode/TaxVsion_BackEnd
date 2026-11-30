using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using SkiaSharp;

namespace TaxVision.Signature.Tests.Sealing;

/// <summary>PDF de prueba hechos con PdfSharp: cada página se da forma y se dibuja en coordenadas de XGraphics.</summary>
public static class TestPages
{
    public sealed record Spec(Action<PdfPage>? Shape = null, Action<XGraphics>? Draw = null);

    public static byte[] Pdf(params Spec[] pages)
    {
        using var document = new PdfDocument();
        foreach (var spec in pages)
        {
            var page = document.AddPage();
            page.Width = XUnit.FromPoint(612);
            page.Height = XUnit.FromPoint(792);
            spec.Shape?.Invoke(page);
            if (spec.Draw is not null)
            {
                using var gfx = XGraphics.FromPdfPage(page);
                spec.Draw(gfx);
            }
        }
        using var stream = new MemoryStream();
        document.Save(stream, closeStream: false);
        return stream.ToArray();
    }

    public static byte[] Letter(Action<XGraphics>? draw = null) => Pdf(new Spec(Draw: draw));

    public static PdfDocument Open(byte[] pdf) => PdfReader.Open(new MemoryStream(pdf), PdfDocumentOpenMode.Import);

    /// <summary>Texto con la línea base en <paramref name="baselineFromBottom"/> pt (página de 792 pt de alto).</summary>
    public static Action<XGraphics> TextAt(double x, double baselineFromBottom, string text = "Form 1040 (2025)") =>
        gfx =>
            gfx.DrawString(
                text,
                new XFont("Helvetica", 7, XFontStyleEx.Regular),
                XBrushes.Black,
                new XPoint(x, 792 - baselineFromBottom)
            );

    public static byte[] Png()
    {
        using var bitmap = new SKBitmap(4, 4);
        bitmap.Erase(SKColors.DarkBlue);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }
}
