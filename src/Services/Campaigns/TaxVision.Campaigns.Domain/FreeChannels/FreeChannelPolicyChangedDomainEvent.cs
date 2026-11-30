using BuildingBlocks.Domain;

namespace TaxVision.Campaigns.Domain.FreeChannels;

/// <summary>Cambió un valor de la política de Push e In-App. Sin tenant: la política es de toda la plataforma.</summary>
public sealed record FreeChannelPolicyChangedDomainEvent(
    string Setting,
    string Before,
    string After,
    Guid ChangedBy,
    DateTime AtUtc
) : IDomainEvent;
