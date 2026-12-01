namespace TaxVision.Tenant.Domain.Brands;

/// <summary>Estado completo pedido para la marca de correo. Colores null = los de la plataforma.</summary>
public sealed record OfficeEmailBrandingDraft(
    string? PrimaryColor,
    string? AccentColor,
    EmailHeaderStyle HeaderStyle,
    bool ShowPhone,
    bool ShowEmail,
    bool ShowWebsite,
    bool ShowBookingLink,
    bool ShowAddress,
    string? SignatureLine,
    string? FooterNote
);
