namespace TaxVision.Scribe.Application.Branding;

/// <summary>
/// Cuerpo de <c>POST /scribe/email-branding/preview</c>: los valores del formulario sin guardar. La oficina sale del
/// token; aquí no hay dónde poner otra.
/// </summary>
/// <param name="Sample"><c>documentRequest</c>, <c>appointment</c> o <c>signature</c>.</param>
/// <param name="Locale"><c>en</c> o <c>es</c>.</param>
public sealed record PreviewEmailBrandingRequest(
    string? Sample,
    string? Locale,
    string? PrimaryColor,
    string? AccentColor,
    string? HeaderStyle,
    bool ShowPhone,
    bool ShowEmail,
    bool ShowWebsite,
    bool ShowBookingLink,
    bool ShowAddress,
    string? SignatureLine,
    string? FooterNote
);
