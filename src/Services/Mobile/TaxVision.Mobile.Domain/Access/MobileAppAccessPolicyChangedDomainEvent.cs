using BuildingBlocks.Domain;

namespace TaxVision.Mobile.Domain.Access;

/// <summary>Cambió el modo del acceso a la app. Sin tenant: la política es de toda la plataforma.</summary>
public sealed record MobileAppAccessPolicyChangedDomainEvent(
    string Setting,
    string Before,
    string After,
    Guid ChangedBy,
    DateTime AtUtc
) : IDomainEvent;
