namespace TaxVision.Scribe.Domain.Templates;

/// <summary>Lo que el catálogo de código dice de una clave: si una oficina puede sustituirla y qué variables declara la de sistema.</summary>
public sealed record TemplateKeyDefinition(
    string TemplateKey,
    bool Overridable,
    IReadOnlyCollection<string> VariableNames
);
