namespace TaxVision.Tenant.Application.Tenants.Abstractions;

/// <summary>Oficinas cerradas cuyo calendario de retención puede tener un paso pendiente (V2-F5-L09).</summary>
public interface ITenantRetentionCandidates
{
    /// <summary>Cerradas, sin purga pedida y con purga hasta <paramref name="purgeOnOrBefore"/>; por id.</summary>
    Task<IReadOnlyList<Guid>> ListDueAsync(
        DateTime purgeOnOrBefore,
        Guid? after,
        int take,
        CancellationToken ct = default
    );
}
