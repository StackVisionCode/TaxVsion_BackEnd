using TaxVision.Postmaster.Domain.Feedback;

namespace TaxVision.Postmaster.Application.Engagement;

/// <summary>D-56: interruptor de aperturas y clics por oficina.</summary>
public interface IEngagementTrackingRepository
{
    /// <summary>Sin fila, encendido.</summary>
    Task<bool> IsEnabledAsync(Guid tenantId, CancellationToken ct = default);

    Task<EngagementTrackingSetting?> GetAsync(Guid tenantId, CancellationToken ct = default);

    Task AddAsync(EngagementTrackingSetting setting, CancellationToken ct = default);
}
