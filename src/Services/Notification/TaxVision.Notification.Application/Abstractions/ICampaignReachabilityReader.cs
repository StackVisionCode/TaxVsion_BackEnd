using TaxVision.Notification.Domain.Preferences;

namespace TaxVision.Notification.Application.Abstractions;

/// <summary>
/// Lo que Notification sabe de la cuenta de portal de cada cliente para una campaña: una sola consulta por lote. Un
/// cliente sin cuenta de portal activa no sale en el resultado.
/// </summary>
public interface ICampaignReachabilityReader
{
    Task<IReadOnlyList<PortalReachabilityFacts>> ReadAsync(
        Guid tenantId,
        IReadOnlyCollection<Guid> customerIds,
        NotificationCategory category,
        DateTime devicesSeenSinceUtc,
        CancellationToken ct
    );
}
