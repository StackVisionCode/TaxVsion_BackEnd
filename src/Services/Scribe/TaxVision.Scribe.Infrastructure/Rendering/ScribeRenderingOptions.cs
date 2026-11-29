namespace TaxVision.Scribe.Infrastructure.Rendering;

/// <summary>Topes del motor (03 §11), sección <c>Scribe:Rendering</c>. Los valores por defecto viven aquí.</summary>
public sealed class ScribeRenderingOptions
{
    public const string SectionName = "Scribe:Rendering";

    /// <summary>Tamaño máximo de lo renderizado (asunto, cuerpo, layout o texto), en bytes UTF-8.</summary>
    public int MaxOutputBytes { get; set; } = 1_048_576;

    /// <summary>Tamaño máximo de la fuente de una plantilla o layout descargada, en bytes UTF-8.</summary>
    public int MaxSourceBytes { get; set; } = 524_288;
}
