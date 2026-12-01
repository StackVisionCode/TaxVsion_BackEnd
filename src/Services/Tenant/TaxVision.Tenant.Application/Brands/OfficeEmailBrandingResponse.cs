using TaxVision.Tenant.Domain.Brands;

namespace TaxVision.Tenant.Application.Brands;

/// <summary>
/// <c>GET/PUT /tenants/{tenantId}/email-branding</c>. <see cref="Version"/> 0 = la oficina usa el diseño por defecto;
/// el siguiente <c>PUT</c> manda la versión que leyó (concurrencia).
/// </summary>
public sealed record OfficeEmailBrandingResponse(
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
    string? FooterNote,
    DateTime? UpdatedAtUtc
)
{
    public static OfficeEmailBrandingResponse From(OfficeEmailBranding branding) =>
        new(
            branding.Version,
            branding.PrimaryColor,
            branding.AccentColor,
            branding.HeaderStyle.ToString(),
            branding.ShowPhone,
            branding.ShowEmail,
            branding.ShowWebsite,
            branding.ShowBookingLink,
            branding.ShowAddress,
            branding.SignatureLine,
            branding.FooterNote,
            branding.UpdatedAtUtc
        );
}
