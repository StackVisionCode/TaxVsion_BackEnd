using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Advanced;
using PdfSharp.Pdf.Content;
using PdfSharp.Pdf.Content.Objects;
using PdfSharp.Pdf.IO;

namespace TaxVision.Signature.Tests.Sealing;

/// <summary>
/// Extrae el texto que dibujan los operadores de texto (Tj/TJ) de un PDF generado por PdfSharp, con el
/// <c>/ToUnicode</c> de cada fuente. Una línea por operador; solo para pruebas.
/// </summary>
public static partial class PdfText
{
    public static string Of(byte[] pdf)
    {
        using var stream = new MemoryStream(pdf);
        using var document = PdfReader.Open(stream, PdfDocumentOpenMode.Import);
        var text = new StringBuilder();
        foreach (var page in document.Pages)
            text.Append(OfPage(page));
        return text.ToString();
    }

    public static string OfPage(PdfPage page)
    {
        var maps = FontMaps(page);
        var text = new StringBuilder();
        Dictionary<int, string>? current = null;
        foreach (var op in Operators(ContentReader.ReadContent(page)))
        {
            if (op.Name == "Tf" && op.Operands[0] is CName name)
                current = maps.GetValueOrDefault(name.Name);
            else if (op.Name is "Tj" or "'" or "\"" && op.Operands[^1] is CString single)
                text.AppendLine(Decode(single, current));
            else if (op.Name == "TJ" && op.Operands[0] is CArray array)
                text.AppendLine(string.Concat(array.OfType<CString>().Select(part => Decode(part, current))));
        }
        return text.ToString();
    }

    private static IEnumerable<COperator> Operators(CSequence sequence)
    {
        foreach (var item in sequence)
        {
            if (item is COperator op)
                yield return op;
            else if (item is CSequence nested)
                foreach (var inner in Operators(nested))
                    yield return inner;
        }
    }

    private static string Decode(CString value, Dictionary<int, string>? map)
    {
        var bytes = Encoding.Latin1.GetBytes(value.Value);
        if (map is null)
            return WinAnsi(bytes);
        var text = new StringBuilder();
        for (var i = 0; i + 1 < bytes.Length; i += 2)
            text.Append(map.GetValueOrDefault((bytes[i] << 8) | bytes[i + 1], "?"));
        return text.ToString();
    }

    // Sin /ToUnicode, PdfSharp escribe WinAnsiEncoding: de 0x80 a 0x9F no coincide con Latin-1.
    private const string WinAnsiHigh =
        "\u20AC\u0081\u201A\u0192\u201E\u2026\u2020\u2021\u02C6\u2030\u0160\u2039\u0152\u008D\u017D\u008F"
        + "\u0090\u2018\u2019\u201C\u201D\u2022\u2013\u2014\u02DC\u2122\u0161\u203A\u0153\u009D\u017E\u0178";

    private static string WinAnsi(byte[] bytes) =>
        string.Concat(bytes.Select(b => b is >= 0x80 and <= 0x9F ? WinAnsiHigh[b - 0x80] : (char)b));

    private static Dictionary<string, Dictionary<int, string>?> FontMaps(PdfPage page)
    {
        var maps = new Dictionary<string, Dictionary<int, string>?>();
        var fonts = page.Resources.Elements.GetDictionary("/Font");
        if (fonts is null)
            return maps;
        foreach (var key in fonts.Elements.Keys)
        {
            var font = Resolve(fonts.Elements[key]);
            var toUnicode = font is null ? null : Resolve(font.Elements["/ToUnicode"]);
            maps[key] = toUnicode?.Stream is { } cmap
                ? ParseCMap(Encoding.Latin1.GetString(cmap.UnfilteredValue))
                : null;
        }
        return maps;
    }

    private static PdfDictionary? Resolve(PdfItem? item) =>
        item is PdfReference reference ? reference.Value as PdfDictionary : item as PdfDictionary;

    private static Dictionary<int, string> ParseCMap(string cmap)
    {
        var map = new Dictionary<int, string>();
        foreach (Match block in BfCharBlock().Matches(cmap))
        foreach (Match pair in HexPair().Matches(block.Groups[1].Value))
            map[Hex(pair.Groups[1].Value)] = Unicode(pair.Groups[2].Value);
        foreach (Match block in BfRangeBlock().Matches(cmap))
        foreach (Match range in HexRange().Matches(block.Groups[1].Value))
        {
            var start = Hex(range.Groups[1].Value);
            var end = Hex(range.Groups[2].Value);
            var first = Hex(range.Groups[3].Value);
            for (var code = start; code <= end; code++)
                map[code] = char.ConvertFromUtf32(first + code - start);
        }
        return map;
    }

    private static int Hex(string hex) => int.Parse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture);

    private static string Unicode(string hex)
    {
        var text = new StringBuilder();
        for (var i = 0; i + 4 <= hex.Length; i += 4)
            text.Append((char)Hex(hex.Substring(i, 4)));
        return text.ToString();
    }

    [GeneratedRegex(@"beginbfchar(.*?)endbfchar", RegexOptions.Singleline)]
    private static partial Regex BfCharBlock();

    [GeneratedRegex(@"beginbfrange(.*?)endbfrange", RegexOptions.Singleline)]
    private static partial Regex BfRangeBlock();

    [GeneratedRegex(@"<([0-9A-Fa-f]+)>\s*<([0-9A-Fa-f]+)>")]
    private static partial Regex HexPair();

    [GeneratedRegex(@"<([0-9A-Fa-f]+)>\s*<([0-9A-Fa-f]+)>\s*<([0-9A-Fa-f]+)>")]
    private static partial Regex HexRange();
}
