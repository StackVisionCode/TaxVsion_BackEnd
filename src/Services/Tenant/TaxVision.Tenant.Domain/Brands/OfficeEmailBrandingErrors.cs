using BuildingBlocks.Results;

namespace TaxVision.Tenant.Domain.Brands;

/// <summary>Errores estables de la marca de correo (03 §6.6). Los textos para el usuario los pone el CRM.</summary>
public static class OfficeEmailBrandingErrors
{
    public static Error InvalidColor(string field) =>
        new("EmailBranding.InvalidColor", $"The {field} must be a color in #RRGGBB format.");

    public static Error LowContrast(string field, double ratio) =>
        new(
            "EmailBranding.LowContrast",
            $"The {field} contrast is {ratio:0.##}:1; at least {OfficeEmailBranding.MinContrast}:1 is required."
        );

    public static Error TextTooLong(string field, int max) =>
        new("EmailBranding.TextTooLong", $"The {field} can have at most {max} characters.");

    public static Error InvalidCharacters(string field) =>
        new("EmailBranding.InvalidCharacters", $"The {field} cannot contain markup or control characters.");

    public static readonly Error VersionConflict = new(
        "EmailBranding.VersionConflict",
        "Someone else saved the email branding first. Reload and try again."
    );
}
