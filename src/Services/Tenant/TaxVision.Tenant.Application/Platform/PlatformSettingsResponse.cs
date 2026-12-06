using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Platform;
using BuildingBlocks.Tenancy;
using TaxVision.Tenant.Domain.Platform;

namespace TaxVision.Tenant.Application.Platform;

/// <summary>
/// Marca y dominio de la plataforma. Es público a propósito (nombre comercial, dominio y correos de
/// contacto ya aparecen en cada correo): lo leen los demás servicios al arrancar y los frontends.
/// </summary>
public sealed record PlatformSettingsResponse(
    long Version,
    string BrandName,
    string LegalName,
    string BaseDomain,
    string ApiHost,
    string AppHost,
    string ClientHost,
    string Website,
    string SupportEmail,
    string BillingEmail,
    DateTime UpdatedAtUtc,
    string? ContactEmail = null,
    string? Phone = null,
    string? PhoneDisplay = null,
    PlatformAddressResponse? Address = null
);

/// <summary>Dirección postal de la plataforma, por partes y en una línea.</summary>
public sealed record PlatformAddressResponse(
    string Line1,
    string? Line2,
    string City,
    string State,
    string PostalCode,
    string Country,
    string Street,
    string SingleLine
);

internal static class PlatformSettingsMapping
{
    public static PlatformSettingsResponse ToResponse(this PlatformSettings settings)
    {
        var contact = settings.Contact.ToShared();
        return new(
            settings.Version,
            settings.BrandName,
            settings.LegalName,
            settings.BaseDomain,
            settings.ApiHost,
            $"app.{settings.BaseDomain}",
            $"client.{settings.BaseDomain}",
            $"https://{settings.BaseDomain}",
            settings.SupportEmail,
            settings.BillingEmail,
            settings.UpdatedAtUtc,
            contact.ContactEmail,
            contact.Phone,
            contact.PhoneDisplay,
            contact.Address is { } a
                ? new PlatformAddressResponse(
                    a.Line1,
                    a.Line2,
                    a.City,
                    a.State,
                    a.PostalCode,
                    a.Country,
                    a.Street,
                    a.SingleLine
                )
                : null
        );
    }

    /// <summary>El contacto con la forma que comparten los servicios.</summary>
    public static PlatformContactInfo ToShared(this PlatformContact contact) =>
        new(
            contact.ContactEmail,
            contact.Phone,
            contact.Address is { } a
                ? new PlatformPostalAddress(a.Line1, a.Line2, a.City, a.State, a.PostalCode, a.Country)
                : null
        );

    public static PlatformSettingsChangedIntegrationEvent ToChangedEvent(
        this PlatformSettings settings,
        string correlationId
    ) =>
        new()
        {
            TenantId = PlatformTenant.Id,
            Version = settings.Version,
            BrandName = settings.BrandName,
            LegalName = settings.LegalName,
            BaseDomain = settings.BaseDomain,
            ApiHost = settings.ApiHost,
            SupportEmail = settings.SupportEmail,
            BillingEmail = settings.BillingEmail,
            ChangedAtUtc = settings.UpdatedAtUtc,
            ContactEmail = settings.ContactEmail,
            Phone = settings.Phone,
            AddressLine1 = settings.AddressLine1,
            AddressLine2 = settings.AddressLine2,
            City = settings.AddressCity,
            State = settings.AddressState,
            PostalCode = settings.AddressPostalCode,
            Country = settings.AddressCountry,
            CorrelationId = correlationId,
        };

    public static BuildingBlocks.Results.Error NotFound { get; } =
        new("PlatformSettings.NotFound", "Platform settings have not been initialized yet.");

    // V2-F8-L13: el dominio y el host de la API tienen endpoint y permiso propios.
    public static BuildingBlocks.Results.Error DomainChangeRequiresDedicatedEndpoint { get; } =
        new(
            "PlatformSettings.DomainChangeRequiresDedicatedEndpoint",
            "Change the base domain and API host from the domain settings."
        );
}
