using TaxVision.Signature.Domain.Requests;

namespace TaxVision.Signature.Application.Sealing;

/// <summary>
/// Modo de pie de un documento al sellar, por este orden: elección del documento (a mano o copiada de la
/// plantilla) → formulario oficial detectado (<see cref="FooterMode.None"/>) → oficina → plataforma
/// (<see cref="FooterMode.Compact"/>). La categoría de la solicitud no interviene.
/// </summary>
public static class FooterPolicy
{
    public const FooterMode PlatformDefault = FooterMode.Compact;

    public static FooterMode Resolve(FooterMode? documentMode, OfficialFormHint? formHint, FooterMode? officeMode)
    {
        if (documentMode is { } chosen)
            return chosen;
        if (formHint is not null)
            return FooterMode.None;
        return officeMode ?? PlatformDefault;
    }
}
