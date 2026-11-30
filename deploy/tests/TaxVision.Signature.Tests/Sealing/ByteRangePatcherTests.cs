using System.Text;
using PdfSharp.Pdf;
using TaxVision.Signature.Infrastructure.Sealing.Pades;

namespace TaxVision.Signature.Tests.Sealing;

/// <summary>El hueco del <c>/ByteRange</c> es la entrada <c>/Contents</c> entera: la cadena hex con sus delimitadores.</summary>
public sealed class ByteRangePatcherTests
{
    [Fact]
    public void Gap_is_the_whole_contents_string_with_its_delimiters()
    {
        var (pdf, range) = Patched();
        var text = Encoding.Latin1.GetString(pdf);

        Assert.Equal('<', text[range.FirstLen]);
        Assert.Equal('>', text[range.Second - 1]);
        Assert.NotEqual('<', text[range.FirstLen - 1]);
        Assert.NotEqual('>', text[range.Second]);
    }

    [Fact]
    public void Byte_range_covers_the_file_up_to_its_end()
    {
        var (pdf, range) = Patched();

        Assert.Equal(0, range.First);
        Assert.Equal(pdf.Length, range.Second + range.SecondLen);
    }

    private static (byte[] Pdf, (int First, int FirstLen, int Second, int SecondLen) Range) Patched()
    {
        var original = BlankPdf();
        var trailer = PdfTrailerParser.Parse(original).Value;
        var layout = new IncrementalSignatureAppender(new PadesOptions()).Append(original, trailer);
        var pdf = layout.PdfWithPlaceholders;

        var patch = ByteRangePatcher.Patch(
            pdf,
            layout.ByteRangeOffset,
            layout.ByteRangeLength,
            layout.ContentsOffset,
            layout.ContentsLength
        );
        Assert.True(patch.IsSuccess);
        return (pdf, ByteRangePatcher.Read(pdf, layout.ByteRangeOffset, layout.ByteRangeLength).Value);
    }

    private static byte[] BlankPdf()
    {
        using var document = new PdfDocument();
        document.AddPage();
        using var stream = new MemoryStream();
        document.Save(stream, closeStream: false);
        return stream.ToArray();
    }
}
