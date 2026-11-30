using BuildingBlocks.Domain;

namespace TaxVision.Auth.Domain.ApplicationAccess;

/// <summary>Cambió el modo del acceso por aplicación. Sin tenant: la política es de toda la plataforma.</summary>
public sealed record PlatformApplicationAccessPolicyChangedDomainEvent(
    string Setting,
    string Before,
    string After,
    Guid ChangedBy,
    DateTime AtUtc
) : IDomainEvent;
