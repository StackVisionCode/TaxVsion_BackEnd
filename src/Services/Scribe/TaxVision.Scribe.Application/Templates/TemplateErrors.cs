using BuildingBlocks.Results;
using TaxVision.Scribe.Domain;
using TaxVision.Scribe.Domain.Templates;
using TaxVision.Scribe.Domain.ValueObjects;

namespace TaxVision.Scribe.Application.Templates;

/// <summary>Códigos estables de escritura de plantillas (03 §6.6).</summary>
public static class TemplateErrors
{
    public static Error KeyNotOverridable(TemplateKey templateKey) =>
        new Error(
            "EmailTemplate.KeyNotOverridable",
            "This email is managed by the platform and cannot be replaced by an office."
        ).WithParams(("templateKey", templateKey.Value));

    /// <summary>
    /// SCR-PD (SCR-011): una plantilla de sistema que el código siembra se cambia en el código, no por la API (el
    /// seeder la pisaría). Null si puede seguir.
    /// </summary>
    public static Error? ManagedByCode(TemplateScope scope, TemplateKey templateKey, TemplateKeyPolicy keyPolicy) =>
        scope == TemplateScope.System && keyPolicy.IsKnown(templateKey)
            ? new Error(
                "EmailTemplate.ManagedByCode",
                "This template is managed in the product code and can't be changed here."
            ).WithParams(("templateKey", templateKey.Value))
            : null;

    /// <summary>Una plantilla de oficina solo se escribe si su clave es sustituible; null si puede seguir.</summary>
    public static Error? ProtectedKey(TemplateScope scope, TemplateKey templateKey, TemplateKeyPolicy keyPolicy) =>
        scope == TemplateScope.Tenant && !keyPolicy.CanTenantOverride(templateKey)
            ? KeyNotOverridable(templateKey)
            : null;
}
