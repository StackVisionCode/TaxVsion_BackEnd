using BuildingBlocks.Domain;

namespace TaxVision.Connectors.Domain.Accounts;

/// <summary>Cambió el modo del tope de buzones. Sin tenant: la política es de toda la plataforma.</summary>
public sealed record MailboxQuotaPolicyChangedDomainEvent(
    string Setting,
    string Before,
    string After,
    Guid ChangedBy,
    DateTime AtUtc
) : IDomainEvent;
