using PdfSharp.Pdf;
using PdfSharp.Pdf.Content;
using PdfSharp.Pdf.Content.Objects;

namespace TaxVision.Signature.Tests.Sealing;

/// <summary>
/// Dónde dibuja una página, en coordenadas PDF: los puntos de los trazos y el origen (línea base) de cada texto,
/// aplicando <c>cm</c> y la matriz de texto. Solo para pruebas.
/// </summary>
public sealed class PageMarks
{
    private PageMarks() { }

    public List<(double X, double Y)> PathPoints { get; } = [];

    public List<TextMark> Texts { get; } = [];

    /// <summary>Operadores de trazo y relleno (S, s, f, F, f*, B, B*, b, b*).</summary>
    public int PaintOperators { get; private set; }

    public sealed record TextMark(double X, double Y, double FontSize, double DirectionX, double DirectionY);

    public static PageMarks Of(PdfPage page)
    {
        var marks = new PageMarks();
        marks.Walk(ContentReader.ReadContent(page));
        return marks;
    }

    private Matrix _ctm = Matrix.Identity;
    private readonly Stack<Matrix> _saved = new();
    private Matrix _tm = Matrix.Identity;
    private Matrix _tlm = Matrix.Identity;
    private double _fontSize;
    private double _leading;

    private void Walk(CSequence sequence)
    {
        foreach (var item in sequence)
        {
            if (item is COperator op)
                Apply(op);
            else if (item is CSequence nested)
                Walk(nested);
        }
    }

    private void Apply(COperator op)
    {
        var n = op.Operands.Select(Number).ToArray();
        switch (op.Name)
        {
            case "q":
                _saved.Push(_ctm);
                break;
            case "Q":
                _ctm = _saved.Count > 0 ? _saved.Pop() : Matrix.Identity;
                break;
            case "cm":
                _ctm = new Matrix(n[0], n[1], n[2], n[3], n[4], n[5]).Times(_ctm);
                break;
            case "m" or "l":
                PathPoints.Add(_ctm.Apply(n[0], n[1]));
                break;
            case "c":
                PathPoints.Add(_ctm.Apply(n[0], n[1]));
                PathPoints.Add(_ctm.Apply(n[2], n[3]));
                PathPoints.Add(_ctm.Apply(n[4], n[5]));
                break;
            case "v" or "y":
                PathPoints.Add(_ctm.Apply(n[0], n[1]));
                PathPoints.Add(_ctm.Apply(n[2], n[3]));
                break;
            case "re":
                PathPoints.Add(_ctm.Apply(n[0], n[1]));
                PathPoints.Add(_ctm.Apply(n[0] + n[2], n[1] + n[3]));
                break;
            case "S" or "s" or "f" or "F" or "f*" or "B" or "B*" or "b" or "b*":
                PaintOperators++;
                break;
            case "BT":
                _tm = _tlm = Matrix.Identity;
                break;
            case "Tf":
                _fontSize = n[1];
                break;
            case "TL":
                _leading = n[0];
                break;
            case "Tm":
                _tm = _tlm = new Matrix(n[0], n[1], n[2], n[3], n[4], n[5]);
                break;
            case "Td" or "TD":
                _tm = _tlm = new Matrix(1, 0, 0, 1, n[0], n[1]).Times(_tlm);
                break;
            case "T*":
                _tm = _tlm = new Matrix(1, 0, 0, 1, 0, -_leading).Times(_tlm);
                break;
            case "Tj" or "TJ" or "'" or "\"":
                var full = _tm.Times(_ctm);
                var origin = full.Apply(0, 0);
                var direction = full.Apply(1, 0);
                Texts.Add(new TextMark(origin.X, origin.Y, _fontSize, direction.X - origin.X, direction.Y - origin.Y));
                break;
        }
    }

    private static double Number(CObject operand) =>
        operand switch
        {
            CReal real => real.Value,
            CInteger integer => integer.Value,
            _ => 0,
        };

    private readonly record struct Matrix(double A, double B, double C, double D, double E, double F)
    {
        public static Matrix Identity => new(1, 0, 0, 1, 0, 0);

        // this × other (convención de PDF: vector fila).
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
}
