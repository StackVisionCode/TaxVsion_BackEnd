using System.Globalization;
using System.Text;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Advanced;

namespace TaxVision.Signature.Infrastructure.Sealing;

/// <summary>
/// Aplana el formulario del original antes de sellar: la apariencia visible de cada campo pasa al contenido de la
/// página, se quitan sus widgets y se borra el <c>/AcroForm</c> (con su <c>/XFA</c>). Así el sellado no conserva
/// campos editables ni huérfanos. Un campo sin apariencia (lector que la regenera) queda sin dibujar.
/// </summary>
public static class AcroFormFlattener
{
    // Bits de /F: oculto (2) y no visible en pantalla (6).
    private const int HiddenFlag = 1 << 1;
    private const int NoViewFlag = 1 << 5;

    /// <summary>Devuelve cuántos widgets se aplanaron; un PDF sin formulario queda igual.</summary>
    public static int Flatten(PdfDocument pdf)
    {
        ArgumentNullException.ThrowIfNull(pdf);
        var catalog = pdf.Internals.Catalog.Elements;
        if (!catalog.ContainsKey("/AcroForm"))
            return 0;

        var flattened = 0;
        foreach (var page in pdf.Pages)
            flattened += FlattenPage(pdf, page);

        catalog.Remove("/AcroForm");
        catalog.Remove("/NeedsRendering");
        return flattened;
    }

    private static int FlattenPage(PdfDocument pdf, PdfPage page)
    {
        var annots = page.Elements.GetArray("/Annots");
        if (annots is null)
            return 0;

        var drawing = new StringBuilder();
        var kept = new List<PdfItem>();
        var flattened = 0;
        for (var i = 0; i < annots.Elements.Count; i++)
        {
            var annot = annots.Elements.GetDictionary(i);
            if (annot is null || annot.Elements.GetName("/Subtype") != "/Widget")
            {
                kept.Add(annots.Elements[i]);
                continue;
            }

            flattened++;
            if (IsVisible(annot) && VisibleAppearance(annot) is { } appearance)
                drawing.Append(DrawOperators(pdf, page, annot, appearance));
        }

        ReplaceAnnotations(page, annots, kept);
        if (drawing.Length > 0)
            AppendToPage(page, drawing.ToString());
        return flattened;
    }

    private static bool IsVisible(PdfDictionary annot)
    {
        var flags = annot.Elements.GetInteger("/F");
        return (flags & (HiddenFlag | NoViewFlag)) == 0;
    }

    // /AP /N: un stream, o un diccionario de estados (casillas) del que vale el de /AS.
    private static PdfDictionary? VisibleAppearance(PdfDictionary annot)
    {
        var normal = annot.Elements.GetDictionary("/AP")?.Elements.GetDictionary("/N");
        if (normal is null)
            return null;
        if (normal.Stream is not null)
            return normal;

        var state = annot.Elements.GetName("/AS");
        return string.IsNullOrEmpty(state) ? null : normal.Elements.GetDictionary(state);
    }

    // Algoritmo de PDF 32000-1 §12.5.5: la BBox transformada por /Matrix se ajusta al /Rect del widget.
    private static string DrawOperators(PdfDocument pdf, PdfPage page, PdfDictionary annot, PdfDictionary appearance)
    {
        var rect = annot.Elements.GetRectangle("/Rect");
        var bbox = appearance.Elements.GetRectangle("/BBox");
        var (minX, minY, maxX, maxY) = TransformedBox(bbox, appearance.Elements.GetArray("/Matrix"));
        if (maxX - minX <= 0 || maxY - minY <= 0 || rect.Width <= 0 || rect.Height <= 0)
            return string.Empty;

        var name = RegisterXObject(pdf, page, appearance);
        var sx = rect.Width / (maxX - minX);
        var sy = rect.Height / (maxY - minY);
        var tx = Math.Min(rect.X1, rect.X2) - minX * sx;
        var ty = Math.Min(rect.Y1, rect.Y2) - minY * sy;
        return string.Create(
            CultureInfo.InvariantCulture,
            $"q {sx:0.#####} 0 0 {sy:0.#####} {tx:0.#####} {ty:0.#####} cm {name} Do Q\n"
        );
    }

    private static (double MinX, double MinY, double MaxX, double MaxY) TransformedBox(
        PdfRectangle bbox,
        PdfArray? matrix
    )
    {
        double a = 1,
            b = 0,
            c = 0,
            d = 1,
            e = 0,
            f = 0;
        if (matrix is { Elements.Count: 6 })
        {
            a = matrix.Elements.GetReal(0);
            b = matrix.Elements.GetReal(1);
            c = matrix.Elements.GetReal(2);
            d = matrix.Elements.GetReal(3);
            e = matrix.Elements.GetReal(4);
            f = matrix.Elements.GetReal(5);
        }

        double[] xs = [bbox.X1, bbox.X2];
        double[] ys = [bbox.Y1, bbox.Y2];
        var points = xs.SelectMany(x => ys.Select(y => (X: a * x + c * y + e, Y: b * x + d * y + f))).ToList();
        return (points.Min(p => p.X), points.Min(p => p.Y), points.Max(p => p.X), points.Max(p => p.Y));
    }

    // La apariencia pasa a ser un Form XObject de los recursos de la página, con un nombre que no choca.
    private static string RegisterXObject(PdfDocument pdf, PdfPage page, PdfDictionary appearance)
    {
        appearance.Elements.SetName("/Type", "/XObject");
        appearance.Elements.SetName("/Subtype", "/Form");
        if (appearance.Reference is null)
            pdf.Internals.AddObject(appearance);

        var resources = page.Elements.GetDictionary("/Resources");
        if (resources is null)
        {
            resources = new PdfDictionary(pdf);
            page.Elements["/Resources"] = resources;
        }
        var xobjects = resources.Elements.GetDictionary("/XObject");
        if (xobjects is null)
        {
            xobjects = new PdfDictionary(pdf);
            resources.Elements["/XObject"] = xobjects;
        }

        var index = xobjects.Elements.Count;
        string name;
        do name = $"/FlatField{index++}";
        while (xobjects.Elements.ContainsKey(name));
        xobjects.Elements[name] = appearance.Reference;
        return name;
    }

    private static void ReplaceAnnotations(PdfPage page, PdfArray annots, List<PdfItem> kept)
    {
        if (kept.Count == 0)
        {
            page.Elements.Remove("/Annots");
            return;
        }
        annots.Elements.Clear();
        foreach (var item in kept)
            annots.Elements.Add(item);
    }

    // El contenido original va entre q/Q: su estado gráfico no afecta a lo que se dibuja encima.
    private static void AppendToPage(PdfPage page, string operators)
    {
        SetStream(page.Contents.PrependContent(), "q\n");
        SetStream(page.Contents.AppendContent(), "Q\n" + operators);
    }

    private static void SetStream(PdfDictionary content, string operators)
    {
        var bytes = Encoding.ASCII.GetBytes(operators);
        if (content.Stream is null)
            content.CreateStream(bytes);
        else
            content.Stream.Value = bytes;
    }
}
