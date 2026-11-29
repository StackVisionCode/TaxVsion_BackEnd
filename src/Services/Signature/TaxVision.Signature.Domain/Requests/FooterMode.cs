namespace TaxVision.Signature.Domain.Requests;

/// <summary>Qué pie se imprime en las páginas del documento sellado.</summary>
public enum FooterMode
{
    /// <summary>Una línea con la referencia corta del original, siempre con la salvaguarda de contenido.</summary>
    Compact = 0,

    /// <summary>Nada.</summary>
    None = 1,
}
