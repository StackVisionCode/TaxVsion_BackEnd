namespace TaxVision.Postmaster.Application.Engagement;

/// <summary>D-56: si la oficina guarda aperturas y clics.</summary>
public sealed record GetEngagementTrackingQuery(Guid TenantId);

public sealed record EngagementTrackingDto(bool Enabled);

public static class GetEngagementTrackingHandler
{
    public static async Task<EngagementTrackingDto> Handle(
        GetEngagementTrackingQuery query,
        IEngagementTrackingRepository repository,
        CancellationToken ct
    ) => new(await repository.IsEnabledAsync(query.TenantId, ct));
}
