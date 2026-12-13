using Wolverine.Attributes;

namespace BuildingBlocks.Messaging.PlatformIntegrationEvents;

/// <summary>
/// Publicado por Tenant cada vez que cambia <c>PlatformSettings</c> (marca, nombre legal, dominio,
/// host de la API, correos de contacto). Lleva la foto COMPLETA, no un diff: el consumer la aplica
/// solo si <see cref="Version"/> es mayor que la que ya tiene, así que reordenar o repetir el mensaje
/// no hace daño. <c>TenantId</c> es siempre el tenant Platform.
/// </summary>
[MessageIdentity("BuildingBlocks.Messaging.PlatformIntegrationEvents.PlatformSettingsChangedIntegrationEvent")]
public sealed record PlatformSettingsChangedIntegrationEvent : IntegrationEvent
{
    public required long Version { get; init; }
    public required string BrandName { get; init; }
    public required string LegalName { get; init; }
    public required string BaseDomain { get; init; }
    public required string ApiHost { get; init; }
    public required string SupportEmail { get; init; }
    public required string BillingEmail { get; init; }
    public required DateTime ChangedAtUtc { get; init; }

    // Contacto público (opcional; un mensaje viejo sin estos campos deja el contacto vacío).
    public string? ContactEmail { get; init; }
    public string? Phone { get; init; }
    public string? AddressLine1 { get; init; }
    public string? AddressLine2 { get; init; }
    public string? City { get; init; }
    public string? State { get; init; }
    public string? PostalCode { get; init; }
    public string? Country { get; init; }

    /// <summary>PW-27: EIN de la plataforma (opcional; un mensaje viejo lo deja vacío).</summary>
    public string? TaxId { get; init; }

    /// <summary>El contacto que lleva el evento; sin calle, la dirección queda vacía.</summary>
    public BuildingBlocks.Platform.PlatformContactInfo ToContact() =>
        new(
            ContactEmail,
            Phone,
            string.IsNullOrWhiteSpace(AddressLine1)
                ? null
                : new BuildingBlocks.Platform.PlatformPostalAddress(
                    AddressLine1,
                    AddressLine2,
                    City ?? string.Empty,
                    State ?? string.Empty,
                    PostalCode ?? string.Empty,
                    Country ?? "US"
                )
        );
}
