using BuildingBlocks.Results;
using TaxVision.Scribe.Domain.Templates;
using TaxVision.Scribe.Domain.ValueObjects;

namespace TaxVision.Scribe.Application.Rendering;

/// <summary>
/// Defensa en lectura de SCR-SEC-01: para una clave que la oficina no puede sustituir pide solo la plantilla de
/// sistema. Las filas de oficina creadas antes del cierre siguen en la base, pero el render no las ve.
/// </summary>
public sealed class ProtectedTemplateReader(IPublishedTemplateReader inner, TemplateKeyPolicy keyPolicy)
    : IPublishedTemplateReader
{
    public Task<Result<PublishedTemplate>> GetByKeyAsync(
        TemplateKey templateKey,
        Guid? tenantId,
        CancellationToken ct = default
    ) => inner.GetByKeyAsync(templateKey, keyPolicy.CanTenantOverride(templateKey) ? tenantId : null, ct);

    public Task<Result<PinnedLayout>> GetPinnedLayoutAsync(
        Guid layoutId,
        int versionNumber,
        CancellationToken ct = default
    ) => inner.GetPinnedLayoutAsync(layoutId, versionNumber, ct);
}
