using Wolverine.Attributes;

namespace BuildingBlocks.Messaging.TenantIntegrationEvents;

/// <summary>
/// SCR-PB: marca de correo vigente de la oficina (Tenant es el dueño; Scribe la proyecta para pintar
/// <c>tenant-base</c>). Estado completo, no delta; <see cref="Version"/> creciente: el consumidor ignora una menor o
/// igual. Sin HTML ni secretos: colores <c>#RRGGBB</c> y textos planos ya validados por Tenant.
/// </summary>
[MessageIdentity("tenant.email_branding.changed.v1")]
public sealed record TenantEmailBrandingChangedIntegrationEvent : IntegrationEvent
{
    public required long Version { get; init; }
    public required DateTime UpdatedAtUtc { get; init; }

    /// <summary>Null = el de la plataforma.</summary>
    public string? PrimaryColor { get; init; }
    public string? AccentColor { get; init; }

    /// <summary><c>LogoAndName</c>, <c>LogoOnly</c> o <c>NameOnly</c>.</summary>
    public string HeaderStyle { get; init; } = "LogoAndName";
    public bool ShowPhone { get; init; }
    public bool ShowEmail { get; init; }
    public bool ShowWebsite { get; init; }
    public bool ShowBookingLink { get; init; }
    public bool ShowAddress { get; init; } = true;
    public string? SignatureLine { get; init; }
    public string? FooterNote { get; init; }
}
