using BuildingBlocks.Messaging.TenantIntegrationEvents;
using TaxVision.Tenant.Domain.Brands;

namespace TaxVision.Tenant.Application.Brands;

/// <summary>Estado completo de la marca de correo hacia Scribe (no un delta): la proyección se ordena por versión.</summary>
public static class OfficeEmailBrandingEvents
{
    public static TenantEmailBrandingChangedIntegrationEvent From(OfficeEmailBranding branding, string correlationId) =>
        new()
        {
            TenantId = branding.TenantId,
            CorrelationId = correlationId,
            Version = branding.Version,
            UpdatedAtUtc = branding.UpdatedAtUtc ?? DateTime.UtcNow,
            PrimaryColor = branding.PrimaryColor,
            AccentColor = branding.AccentColor,
            HeaderStyle = branding.HeaderStyle.ToString(),
            ShowPhone = branding.ShowPhone,
            ShowEmail = branding.ShowEmail,
            ShowWebsite = branding.ShowWebsite,
            ShowBookingLink = branding.ShowBookingLink,
            ShowAddress = branding.ShowAddress,
            SignatureLine = branding.SignatureLine,
            FooterNote = branding.FooterNote,
        };
}
