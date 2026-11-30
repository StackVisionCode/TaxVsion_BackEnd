using BuildingBlocks.Domain;

namespace TaxVision.Signature.Domain.Quota;

/// <summary>Cambió el modo de la cuota de firmas. Sin tenant: la política es de toda la plataforma.</summary>
public sealed record SignatureQuotaPolicyChangedDomainEvent(
    string Setting,
    string Before,
    string After,
    Guid ChangedBy,
    DateTime AtUtc
) : IDomainEvent;
