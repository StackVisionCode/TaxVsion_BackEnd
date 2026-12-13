namespace TaxVision.Documents.Infrastructure.Rendering;

/// <summary>
/// Política del HTML que imprime Chromium (SP-08). Segunda barrera además del bloqueo de red:
/// solo se permiten estilos en línea e imágenes y fuentes embebidas (data:).
/// </summary>
public static class PdfHtmlPolicy
{
    public const string ContentSecurityPolicy =
        "default-src 'none'; img-src data:; font-src data:; style-src 'unsafe-inline'; base-uri 'none'; form-action 'none'";

    private const string Meta =
        "<meta http-equiv=\"Content-Security-Policy\" content=\"" + ContentSecurityPolicy + "\">";

    public static string WithContentSecurityPolicy(string html)
    {
        var head = html.IndexOf("<head>", StringComparison.OrdinalIgnoreCase);
        return head < 0 ? Meta + html : html.Insert(head + "<head>".Length, Meta);
    }
}
