using System.Text.RegularExpressions;

namespace TaxVision.Signature.Domain.Requests;

/// <summary>
/// Lista cerrada de formularios oficiales que se reconocen por el título interno del PDF o por el nombre del
/// documento. Es una heurística: lo que no reconoce queda protegido por la salvaguarda del pie y la elección manual.
/// </summary>
public static partial class OfficialFormCatalog
{
    /// <summary>Pista del título interno del PDF; si no dice nada, la del nombre del documento.</summary>
    public static OfficialFormHint? Detect(string? pdfTitle, string? documentName) =>
        FromText(pdfTitle) ?? FromText(documentName);

    /// <summary>Pista de un texto suelto. El 8879/8878 va primero: su título suele nombrar también al 1040.</summary>
    public static OfficialFormHint? FromText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        if (Form8878Or8879Pattern().IsMatch(text))
            return OfficialFormHint.Form8878Or8879;
        if (Form8453Pattern().IsMatch(text))
            return OfficialFormHint.Form8453;
        if (Form1040Pattern().IsMatch(text))
            return OfficialFormHint.Form1040Family;
        return null;
    }

    // Número de formulario como palabra propia: «1040», «1040-SR», «1040-X»; no «10400» ni «21040».
    [GeneratedRegex(@"(?<!\d)887[89](?!\d)", RegexOptions.CultureInvariant)]
    private static partial Regex Form8878Or8879Pattern();

    [GeneratedRegex(@"(?<!\d)8453(?!\d)", RegexOptions.CultureInvariant)]
    private static partial Regex Form8453Pattern();

    [GeneratedRegex(@"(?<!\d)1040(?!\d)", RegexOptions.CultureInvariant)]
    private static partial Regex Form1040Pattern();
}
