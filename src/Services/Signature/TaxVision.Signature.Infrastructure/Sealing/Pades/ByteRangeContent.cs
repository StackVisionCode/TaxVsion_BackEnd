using Org.BouncyCastle.Cms;

namespace TaxVision.Signature.Infrastructure.Sealing.Pades;

/// <summary>
/// Contenido firmado de una firma PDF: los dos tramos del <c>/ByteRange</c>, escritos desde el mismo
/// <c>byte[]</c> sin copiar el PDF.
/// </summary>
public sealed class ByteRangeContent(byte[] pdf, int first, int firstLen, int second, int secondLen) : CmsProcessable
{
    public void Write(Stream outStream)
    {
        outStream.Write(pdf, first, firstLen);
        outStream.Write(pdf, second, secondLen);
    }
}
