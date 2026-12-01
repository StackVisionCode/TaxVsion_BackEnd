namespace TaxVision.Scribe.Domain.Templates;

/// <summary>
/// Lo que el catálogo de código dice de una clave: si una oficina puede sustituirla, qué variables declara la de
/// sistema y por dónde puede salir (<see cref="SenderPolicy"/>; null en claves sin política declarada).
/// </summary>
public sealed record TemplateKeyDefinition(
    string TemplateKey,
    bool Overridable,
    IReadOnlyCollection<string> VariableNames,
    SenderPolicy? SenderPolicy = null
);
