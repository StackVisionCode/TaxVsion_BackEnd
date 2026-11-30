using PdfSharp.Drawing;
using PdfSharp.Pdf;

namespace TaxVision.Signature.Infrastructure.Sealing.Geometry;

/// <summary>
/// La página tal como la muestra el lector (y el visor del editor, pdf.js): el <c>CropBox</c> recortado al
/// <c>MediaBox</c> (sin <c>CropBox</c>, el <c>MediaBox</c>) con <c>/Rotate</c> aplicado. Un solo cálculo para
/// el pie, los campos estampados y las copias parciales. Coordenadas visibles con origen abajo a la izquierda.
/// </summary>
public sealed class VisiblePage
{
    private VisiblePage(PdfBox box, int rotate)
    {
        Box = box;
        Rotate = rotate;
    }

    /// <summary>Caja visible en coordenadas PDF, antes de rotar.</summary>
    public PdfBox Box { get; }

    /// <summary>Rotación normalizada: 0, 90, 180 o 270 (en sentido horario, como <c>/Rotate</c>).</summary>
    public int Rotate { get; }

    public double Width => Rotate is 90 or 270 ? Box.Height : Box.Width;

    public double Height => Rotate is 90 or 270 ? Box.Width : Box.Height;

    public static VisiblePage From(PdfPage page)
    {
        ArgumentNullException.ThrowIfNull(page);
        // Solo se lee el CropBox si la página lo trae: el getter de PDFsharp crea uno vacío [0 0 0 0] y el lector
        // mostraría la página en blanco.
        var crop = page.Elements.ContainsKey("/CropBox") ? page.CropBox : null;
        return Of(ToBox(page.MediaBox), crop is null || crop.IsZero ? null : ToBox(crop), page.Rotate);
    }

    public static VisiblePage Of(PdfBox mediaBox, PdfBox? cropBox, int rotate)
    {
        var media = Normalize(mediaBox);
        var box = media;
        if (cropBox is { } crop)
        {
            crop = Normalize(crop);
            var clipped = new PdfBox(
                Math.Max(media.Left, crop.Left),
                Math.Max(media.Bottom, crop.Bottom),
                Math.Min(media.Right, crop.Right),
                Math.Min(media.Top, crop.Top)
            );
            // Un CropBox fuera del MediaBox no deja nada visible: se usa el MediaBox.
            if (clipped.Width > 0 && clipped.Height > 0)
                box = clipped;
        }
        return new VisiblePage(box, NormalizeRotation(rotate));
    }

    /// <summary>Punto visible (origen abajo a la izquierda) en coordenadas PDF.</summary>
    public (double X, double Y) ToPdf(double x, double y) =>
        Rotate switch
        {
            90 => (Box.Right - y, Box.Bottom + x),
            180 => (Box.Right - x, Box.Top - y),
            270 => (Box.Left + y, Box.Top - x),
            _ => (Box.Left + x, Box.Bottom + y),
        };

    /// <summary>Punto PDF en coordenadas visibles (origen abajo a la izquierda).</summary>
    public (double X, double Y) FromPdf(double x, double y) =>
        Rotate switch
        {
            90 => (y - Box.Bottom, Box.Right - x),
            180 => (Box.Right - x, Box.Top - y),
            270 => (Box.Top - y, x - Box.Left),
            _ => (x - Box.Left, y - Box.Bottom),
        };

    /// <summary>
    /// Transformación de XGraphics para dibujar en la página visible con origen arriba a la izquierda (como
    /// XGraphics). PdfSharp lleva el punto (x, y) de XGraphics al PDF como (x, alto − y), sin el origen del
    /// MediaBox: <paramref name="graphicsPageHeight"/> es <c>page.Height</c>.
    /// </summary>
    public XMatrix DrawingTransform(double graphicsPageHeight) =>
        Rotate switch
        {
            90 => new XMatrix(0, -1, 1, 0, Box.Left, graphicsPageHeight - Box.Bottom),
            180 => new XMatrix(-1, 0, 0, -1, Box.Right, graphicsPageHeight - Box.Bottom),
            270 => new XMatrix(0, 1, -1, 0, Box.Right, graphicsPageHeight - Box.Top),
            _ => new XMatrix(1, 0, 0, 1, Box.Left, graphicsPageHeight - Box.Top),
        };

    /// <summary>
    /// Abre un XGraphics sobre la página con la vista ya aplicada. En la página normal (sin rotar ni recortar)
    /// no agrega transformación: el contenido sale igual que antes.
    /// </summary>
    public XGraphics OpenGraphics(PdfPage page)
    {
        var gfx = XGraphics.FromPdfPage(page, XGraphicsPdfPageOptions.Append);
        var pageHeight = page.Height.Point;
        if (Rotate != 0 || Box.Left != 0 || Math.Abs(pageHeight - Box.Top) > 0.0001)
            gfx.MultiplyTransform(DrawingTransform(pageHeight));
        return gfx;
    }

    private static PdfBox ToBox(PdfRectangle rectangle) => new(rectangle.X1, rectangle.Y1, rectangle.X2, rectangle.Y2);

    private static PdfBox Normalize(PdfBox box) =>
        new(
            Math.Min(box.Left, box.Right),
            Math.Min(box.Bottom, box.Top),
            Math.Max(box.Left, box.Right),
            Math.Max(box.Bottom, box.Top)
        );

    private static int NormalizeRotation(int rotate)
    {
        var turns = (int)Math.Round(rotate / 90.0);
        return ((turns % 4) + 4) % 4 * 90;
    }
}
