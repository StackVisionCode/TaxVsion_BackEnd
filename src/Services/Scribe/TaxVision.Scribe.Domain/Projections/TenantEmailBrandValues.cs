namespace TaxVision.Scribe.Domain.Projections;

/// <summary>
/// Valores de la marca de correo de una oficina tal como los pinta <c>tenant-base</c>: los de la proyección o, en la
/// vista previa, los que la oficina todavía no guardó. Datos, nunca HTML.
/// </summary>
public sealed record TenantEmailBrandValues(
    long Version,
    string? PrimaryColor,
    string? AccentColor,
    string HeaderStyle,
    bool ShowPhone,
    bool ShowEmail,
    bool ShowWebsite,
    bool ShowBookingLink,
    bool ShowAddress,
    string? SignatureLine,
    string? FooterNote
);
