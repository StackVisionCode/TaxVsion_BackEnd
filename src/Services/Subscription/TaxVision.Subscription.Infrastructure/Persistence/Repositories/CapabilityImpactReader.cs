using Microsoft.EntityFrameworkCore;
using TaxVision.Subscription.Application.Catalog.Capabilities;
using TaxVision.Subscription.Domain.AddOns;

namespace TaxVision.Subscription.Infrastructure.Persistence.Repositories;

// IgnoreQueryFilters: lectura de plataforma (solo PlatformAdmin), cruza oficinas a propósito.
public sealed class CapabilityImpactReader(SubscriptionDbContext db) : ICapabilityImpactReader
{
    public async Task<int> CountOfficesWithKeyOnAsync(string key, CancellationToken ct = default) =>
        await db
            .Database.SqlQuery<int>(
                $"""
                SELECT COUNT(*) AS [Value]
                FROM [TenantEntitlementSnapshots] s
                WHERE EXISTS (
                    SELECT 1 FROM OPENJSON(s.[EntriesJson])
                    WITH ([Key] nvarchar(200) '$.Key', [Value] nvarchar(100) '$.Value') e
                    WHERE e.[Key] = {key} AND LOWER(e.[Value]) = 'true'
                )
                """
            )
            .SingleAsync(ct);

    public async Task<IReadOnlyList<OwnedAddOn>> ListOwnedAddOnsAsync(
        IReadOnlyCollection<Guid> addOnDefinitionIds,
        CancellationToken ct = default
    )
    {
        if (addOnDefinitionIds.Count == 0)
            return [];

        return await db
            .TenantAddOns.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(addOn =>
                addOnDefinitionIds.Contains(addOn.AddOnDefinitionId)
                && (
                    addOn.Status == AddOnStatus.Active
                    || addOn.Status == AddOnStatus.PastDue
                    || addOn.Status == AddOnStatus.Paused
                )
            )
            .Select(addOn => new OwnedAddOn(addOn.TenantId, addOn.AddOnDefinitionId, addOn.Status))
            .ToListAsync(ct);
    }
}
