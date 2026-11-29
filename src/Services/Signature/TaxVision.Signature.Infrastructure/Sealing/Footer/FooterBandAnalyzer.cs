using PdfSharp.Pdf;
using PdfSharp.Pdf.Advanced;
using PdfSharp.Pdf.Content;
using PdfSharp.Pdf.Content.Objects;
using TaxVision.Signature.Infrastructure.Sealing.Geometry;

namespace TaxVision.Signature.Infrastructure.Sealing.Footer;

/// <summary>
/// Salvaguarda de contenido: dice si la franja del pie (16 a 29 pt de la página visible) ya tiene texto, imagen,
/// trazos o un campo. Un relleno que cubre el 90 % de la página es fondo y no cuenta. Si la página no se entiende
/// (contenido ilegible, XObject desconocido, sombreado, demasiados operadores o anidación) se trata como ocupada.
/// </summary>
public static class FooterBandAnalyzer
{
    public const int DefaultOperatorLimit = 200_000;
    private const int MaxFormDepth = 8;
    private const double BackgroundShare = 0.9;

    public static bool IsOccupied(PdfPage page, VisiblePage visible, int operatorLimit = DefaultOperatorLimit)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(visible);
        try
        {
            var band = FooterLayout.Band(visible.Width);
            if (AnnotationTouches(page, visible, band))
                return true;

            var scan = new BandScan(visible, band, operatorLimit);
            scan.Walk(ContentReader.ReadContent(page), page.Resources, Matrix.Identity, depth: 0);
            return scan.Occupied;
        }
        catch (Exception)
        {
            // Fallar cerrado: la página queda sin pie y el sellado sigue.
            return true;
        }
    }

    // Campos y anotaciones visibles; los enlaces, las notas emergentes y lo oculto no cuentan.
    private static bool AnnotationTouches(PdfPage page, VisiblePage visible, PdfBox band)
    {
        var annotations = page.Elements.GetArray("/Annots");
        if (annotations is null)
            return false;
        for (var i = 0; i < annotations.Elements.Count; i++)
        {
            if (Resolve(annotations.Elements[i]) is not { } annotation)
                continue;
            var subtype = annotation.Elements.GetName("/Subtype");
            const int hidden = 2;
            if (subtype is "/Link" or "/Popup" || (annotation.Elements.GetInteger("/F") & hidden) != 0)
                continue;
            if (annotation.Elements.GetArray("/Rect") is not { Elements.Count: 4 } rect)
                continue;
            var corners = new[]
            {
                (Number(rect.Elements[0]), Number(rect.Elements[1])),
                (Number(rect.Elements[2]), Number(rect.Elements[3])),
            };
            if (Touches(Bounds(corners.Select(point => visible.FromPdf(point.Item1, point.Item2))), band))
                return true;
        }
        return false;
    }

    internal static PdfDictionary? Resolve(PdfItem? item) =>
        item is PdfReference reference ? reference.Value as PdfDictionary : item as PdfDictionary;

    private static double Number(PdfItem item) =>
        item switch
        {
            PdfInteger integer => integer.Value,
            PdfReal real => real.Value,
            _ => throw new InvalidOperationException("Not a number."),
        };

    private static PdfBox Bounds(IEnumerable<(double X, double Y)> points)
    {
        double left = double.MaxValue,
            bottom = double.MaxValue,
            right = double.MinValue,
            top = double.MinValue;
        foreach (var (x, y) in points)
        {
            left = Math.Min(left, x);
            bottom = Math.Min(bottom, y);
            right = Math.Max(right, x);
            top = Math.Max(top, y);
        }
        return new PdfBox(left, bottom, right, top);
    }

    private static bool Touches(PdfBox box, PdfBox band) =>
        box.Left <= box.Right
        && box.Left < band.Right
        && box.Right > band.Left
        && box.Bottom < band.Top
        && box.Top > band.Bottom;

    /// <summary>Matriz afín de PDF (vector fila).</summary>
    private readonly record struct Matrix(double A, double B, double C, double D, double E, double F)
    {
        public static Matrix Identity => new(1, 0, 0, 1, 0, 0);

        public Matrix Times(Matrix o) =>
            new(
                A * o.A + B * o.C,
                A * o.B + B * o.D,
                C * o.A + D * o.C,
                C * o.B + D * o.D,
                E * o.A + F * o.C + o.E,
                E * o.B + F * o.D + o.F
            );

        public (double X, double Y) Apply(double x, double y) => (A * x + C * y + E, B * x + D * y + F);
    }

    /// <summary>Recorrido de los operadores de una página con su matriz actual y la de texto.</summary>
    private sealed class BandScan(VisiblePage visible, PdfBox band, int operatorLimit)
    {
        private readonly double _pageArea = visible.Width * visible.Height;
        private readonly List<(double X, double Y)> _path = [];
        private readonly Stack<Matrix> _saved = new();
        private Matrix _ctm = Matrix.Identity;
        private Matrix _tm = Matrix.Identity;
        private Matrix _tlm = Matrix.Identity;
        private double _fontSize;
        private double _leading;
        private int _operators;

        public bool Occupied { get; private set; }

        public void Walk(CSequence sequence, PdfDictionary? resources, Matrix ctm, int depth)
        {
            _ctm = ctm;
            WalkItems(sequence, resources, depth);
        }

        private void WalkItems(CSequence sequence, PdfDictionary? resources, int depth)
        {
            foreach (var item in sequence)
            {
                if (Occupied)
                    return;
                if (item is COperator op)
                    Apply(op, resources, depth);
                else if (item is CSequence nested)
                    WalkItems(nested, resources, depth);
            }
        }

        private void Apply(COperator op, PdfDictionary? resources, int depth)
        {
            if (++_operators > operatorLimit)
            {
                Occupied = true;
                return;
            }

            switch (op.Name)
            {
                case "q":
                    _saved.Push(_ctm);
                    break;
                case "Q":
                    _ctm = _saved.Count > 0 ? _saved.Pop() : _ctm;
                    break;
                case "cm":
                    _ctm = MatrixOf(op).Times(_ctm);
                    break;
                case "m" or "l" or "c" or "v" or "y":
                    AddPathPoints(op);
                    break;
                case "re":
                    AddRectangle(op);
                    break;
                case "S" or "s":
                    Paint(fill: false);
                    break;
                case "f" or "F" or "f*" or "B" or "B*" or "b" or "b*":
                    Paint(fill: true);
                    break;
                case "n":
                    _path.Clear();
                    break;
                case "sh":
                    // Sombreado: su alcance no se conoce.
                    Occupied = true;
                    break;
                case "Do":
                    DrawXObject(op, resources, depth);
                    break;
                case "BI" or "EI":
                    MarkUnitSquare();
                    break;
                default:
                    ApplyText(op);
                    break;
            }
        }

        private void ApplyText(COperator op)
        {
            switch (op.Name)
            {
                case "BT":
                    _tm = _tlm = Matrix.Identity;
                    break;
                case "Tf":
                    _fontSize = Operand(op, 1);
                    break;
                case "TL":
                    _leading = Operand(op, 0);
                    break;
                case "Tm":
                    _tm = _tlm = MatrixOf(op);
                    break;
                case "Td":
                    _tm = _tlm = new Matrix(1, 0, 0, 1, Operand(op, 0), Operand(op, 1)).Times(_tlm);
                    break;
                case "TD":
                    _leading = -Operand(op, 1);
                    _tm = _tlm = new Matrix(1, 0, 0, 1, Operand(op, 0), Operand(op, 1)).Times(_tlm);
                    break;
                case "T*" or "'" or "\"":
                    _tm = _tlm = new Matrix(1, 0, 0, 1, 0, -_leading).Times(_tlm);
                    if (op.Name != "T*")
                        MarkText(op);
                    break;
                case "Tj" or "TJ":
                    MarkText(op);
                    break;
            }
        }

        // La línea base con el alto del cuerpo; el ancho es una estimación holgada (no se mide el texto).
        private void MarkText(COperator op)
        {
            var glyphs = op.Operands.Sum(GlyphBytes);
            var size = Math.Abs(_fontSize) < 0.0001 ? 1 : Math.Abs(_fontSize);
            var width = Math.Max(1, glyphs) * size * 0.6;
            var full = _tm.Times(_ctm);
            var corners = new[] { (0.0, -0.25 * size), (0.0, size), (width, -0.25 * size), (width, size) };
            var box = Bounds(corners.Select(corner => ToVisible(full, corner.Item1, corner.Item2)));
            var page = new PdfBox(0, band.Bottom, visible.Width, band.Top);
            if (Touches(box, page))
                Occupied = true;
        }

        private static int GlyphBytes(CObject operand) =>
            operand switch
            {
                CString text => text.Value.Length,
                CArray array => array.Sum(GlyphBytes),
                _ => 0,
            };

        private void AddPathPoints(COperator op)
        {
            for (var i = 0; i + 1 < op.Operands.Count; i += 2)
                _path.Add(ToVisible(_ctm, Operand(op, i), Operand(op, i + 1)));
        }

        private void AddRectangle(COperator op)
        {
            double x = Operand(op, 0),
                y = Operand(op, 1),
                w = Operand(op, 2),
                h = Operand(op, 3);
            _path.Add(ToVisible(_ctm, x, y));
            _path.Add(ToVisible(_ctm, x + w, y));
            _path.Add(ToVisible(_ctm, x, y + h));
            _path.Add(ToVisible(_ctm, x + w, y + h));
        }

        private void Paint(bool fill)
        {
            if (_path.Count == 0)
                return;
            var box = Bounds(_path);
            _path.Clear();
            // Un relleno que cubre casi toda la página es un fondo.
            if (fill && box.Width * box.Height >= BackgroundShare * _pageArea)
                return;
            if (Touches(box, band))
                Occupied = true;
        }

        private void DrawXObject(COperator op, PdfDictionary? resources, int depth)
        {
            var name = op.Operands.Count > 0 && op.Operands[0] is CName cname ? cname.Name : null;
            var xobjects = resources?.Elements.GetDictionary("/XObject");
            if (name is null || Resolve(xobjects?.Elements[name]) is not { } xobject)
            {
                Occupied = true;
                return;
            }

            if (xobject.Elements.GetName("/Subtype") == "/Image")
            {
                MarkUnitSquare();
                return;
            }

            DrawForm(xobject, depth);
        }

        private void DrawForm(PdfDictionary form, int depth)
        {
            if (depth + 1 > MaxFormDepth || form.Stream is null)
            {
                Occupied = true;
                return;
            }

            var matrix = form.Elements.GetArray("/Matrix") is { Elements.Count: 6 } m
                ? new Matrix(
                    Number(m.Elements[0]),
                    Number(m.Elements[1]),
                    Number(m.Elements[2]),
                    Number(m.Elements[3]),
                    Number(m.Elements[4]),
                    Number(m.Elements[5])
                )
                : Matrix.Identity;
            var resources = Resolve(form.Elements["/Resources"]);
            var content = ContentReader.ReadContent(form.Stream.UnfilteredValue);

            var outer = (_ctm, _tm, _tlm, _saved.Count);
            _ctm = matrix.Times(_ctm);
            WalkItems(content, resources, depth + 1);
            (_ctm, _tm, _tlm, _) = outer;
            while (_saved.Count > outer.Count)
                _saved.Pop();
        }

        private void MarkUnitSquare()
        {
            var corners = new[] { (0.0, 0.0), (1.0, 0.0), (0.0, 1.0), (1.0, 1.0) };
            if (Touches(Bounds(corners.Select(corner => ToVisible(_ctm, corner.Item1, corner.Item2))), band))
                Occupied = true;
        }

        private (double X, double Y) ToVisible(Matrix matrix, double x, double y)
        {
            var (px, py) = matrix.Apply(x, y);
            return visible.FromPdf(px, py);
        }

        private static Matrix MatrixOf(COperator op) =>
            new(Operand(op, 0), Operand(op, 1), Operand(op, 2), Operand(op, 3), Operand(op, 4), Operand(op, 5));

        private static double Operand(COperator op, int index) =>
            op.Operands[index] switch
            {
                CReal real => real.Value,
                CInteger integer => integer.Value,
                _ => throw new InvalidOperationException($"Operand {index} of {op.Name} is not a number."),
            };
    }
}
