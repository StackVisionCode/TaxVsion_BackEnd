using System.Security.Cryptography;
using BuildingBlocks.Common;
using BuildingBlocks.Messaging.AuthIntegrationEvents;
using TaxVision.Auth.Domain.Platform.Events;

namespace TaxVision.Auth.Application.Platform.Incidents;

/// <summary>
/// Traduce el aviso pedido a una oficina en el evento de integración (por el outbox). El id sale del incidente y de la
/// oficina: un reintento repite el mismo id y Notification no manda un segundo correo.
/// </summary>
public static class SecurityIncidentOfficeNoticeRequestedDomainEventHandler
{
    public static SecurityIncidentOfficeNoticeRequestedIntegrationEvent Handle(
        SecurityIncidentOfficeNoticeRequested requested,
        ICorrelationContext correlation
    ) =>
        new()
        {
            EventId = EventIdFor(requested.IncidentId, requested.OfficeTenantId),
            TenantId = requested.OfficeTenantId,
            OccurredOn = requested.RequestedAtUtc,
            CorrelationId = correlation.CorrelationId,
            IncidentId = requested.IncidentId,
            DiscoveredAtUtc = requested.DiscoveredAtUtc,
            Severity = requested.Severity.ToString(),
            AffectedCount = requested.AffectedCount,
            DataEncryption = requested.DataEncryption.ToString(),
        };

    private static Guid EventIdFor(Guid incidentId, Guid officeTenantId)
    {
        var hash = MD5.HashData([.. incidentId.ToByteArray(), .. officeTenantId.ToByteArray()]);
        hash[6] = (byte)((hash[6] & 0x0F) | 0x30);
        hash[8] = (byte)((hash[8] & 0x3F) | 0x80);
        return new Guid(hash);
    }
}
