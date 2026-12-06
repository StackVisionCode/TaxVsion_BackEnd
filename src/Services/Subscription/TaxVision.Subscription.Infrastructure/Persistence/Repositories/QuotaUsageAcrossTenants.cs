using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using TaxVision.Subscription.Application.Quotas;
using TaxVision.Subscription.Domain.Subscriptions;
using TaxVision.Subscription.Infrastructure.Persistence.Configurations;

namespace TaxVision.Subscription.Infrastructure.Persistence.Repositories;

// IgnoreQueryFilters: lectura de plataforma (solo PlatformAdmin), cruza oficinas a propósito.
public sealed class QuotaUsageAcrossTenants(SubscriptionDbContext db) : IQuotaUsageAcrossTenants
{
    public async Task<IReadOnlyList<TenantQuotaUsage>> ListLatestUsageAsync(string key, CancellationToken ct = default)
    {
        var used = (await ListLatestUsedAsync([key], ct))[key];
        if (used.Count == 0)
            return [];

        // El tope efectivo sale de la foto de entitlements de cada oficina (plan + add-ons + excepciones). Se lee el
        // JSON tal cual y solo la clave pedida: reconstruir miles de fotos completas costaba más de un segundo.
        var tenantsJson = JsonSerializer.Serialize(used.Select(r => r.TenantId));
        var snapshots = await db
            .Database.SqlQuery<SnapshotJson>(
                $"""
                SELECT s.[TenantId], s.[EntriesJson]
                FROM [TenantEntitlementSnapshots] s
                WHERE s.[TenantId] IN (SELECT [value] FROM OPENJSON({tenantsJson}) WITH ([value] uniqueidentifier '$'))
                """
            )
            .ToListAsync(ct);
        var values = snapshots.ToDictionary(
            s => s.TenantId,
            s => TenantEntitlementSnapshotConfiguration.ReadValue(s.EntriesJson, key)
        );

        return used.Select(r => new TenantQuotaUsage(r.TenantId, r.Used, values.GetValueOrDefault(r.TenantId)))
            .ToList();
    }

    public async Task<IReadOnlyDictionary<string, IReadOnlyList<TenantKeyUsage>>> ListLatestUsedAsync(
        IReadOnlyCollection<string> keys,
        CancellationToken ct = default
    )
    {
        // Solo oficinas con suscripción vigente (la de plataforma nunca tiene) y solo su período más reciente.
        var rows = await db
            .UsageSummaries.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(s =>
                keys.Contains(s.Key)
                && s.PeriodStartUtc
                    == db.UsageSummaries.IgnoreQueryFilters()
                        .Where(other => other.TenantId == s.TenantId && other.Key == s.Key)
                        .Max(other => other.PeriodStartUtc)
                && db.Subscriptions.IgnoreQueryFilters()
                    .Any(sub =>
                        sub.TenantId == s.TenantId
                        && sub.Status != SubscriptionStatus.Cancelled
                        && sub.Status != SubscriptionStatus.Expired
                    )
            )
            .Select(s => new
            {
                s.TenantId,
                s.Key,
                s.Used,
            })
            .ToListAsync(ct);

        // Dos períodos con el mismo inicio: queda uno.
        var byKey = rows.GroupBy(r => r.Key, StringComparer.Ordinal)
            .ToDictionary(
                g => g.Key,
                g =>
                    (IReadOnlyList<TenantKeyUsage>)
                        g.DistinctBy(r => r.TenantId).Select(r => new TenantKeyUsage(r.TenantId, r.Used)).ToList(),
                StringComparer.Ordinal
            );
        return keys.Distinct(StringComparer.Ordinal)
            .ToDictionary(k => k, k => byKey.GetValueOrDefault(k) ?? [], StringComparer.Ordinal);
    }

    public async Task<IReadOnlyDictionary<Guid, string?>> ListEffectiveValuesAsync(
        string key,
        IReadOnlyCollection<Guid> tenantIds,
        CancellationToken ct = default
    )
    {
        var snapshots = await db
            .EntitlementSnapshots.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(s => tenantIds.Contains(s.TenantId))
            .ToListAsync(ct);
        return snapshots.ToDictionary(s => s.TenantId, s => s.FindByKey(key)?.Value);
    }

    private sealed record SnapshotJson(Guid TenantId, string? EntriesJson);
}
