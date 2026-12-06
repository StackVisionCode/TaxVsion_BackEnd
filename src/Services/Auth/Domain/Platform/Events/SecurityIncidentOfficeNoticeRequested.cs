using BuildingBlocks.Domain;

namespace TaxVision.Auth.Domain.Platform.Events;

/// <summary>
/// Se pidió el aviso a una oficina afectada. Solo lleva los datos de esa oficina: su id, su total y los datos del
/// incidente; ni título ni nombres.
/// </summary>
public sealed record SecurityIncidentOfficeNoticeRequested(
    Guid IncidentId,
    Guid OfficeTenantId,
    DateTime DiscoveredAtUtc,
    SecurityIncidentSeverity Severity,
    int AffectedCount,
    SecurityIncidentDataEncryption DataEncryption,
    DateTime RequestedAtUtc
) : IDomainEvent;
