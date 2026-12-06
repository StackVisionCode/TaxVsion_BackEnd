using BuildingBlocks.Common;
using BuildingBlocks.Entitlements;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using TaxVision.Subscription.Application.Admin.Queries;
using TaxVision.Subscription.Domain.Quotas;

namespace TaxVision.Subscription.Application.Quotas;

/// <summary>
/// V2-F6-L19: oficinas cuyo consumo de una clave de cupo vendible llega al umbral (porcentaje) de su tope efectivo.
/// Solo lectura; tope de 100 por página y total.
/// </summary>
public sealed record ListTenantsNearQuotaLimitQuery(string Key, int ThresholdPct = 80, int Page = 1, int PageSize = 20);

/// <summary>Último consumo conocido de una oficina con suscripción y el valor de la clave en su foto de entitlements.</summary>
public sealed record TenantQuotaUsage(Guid TenantId, long Used, string? EffectiveValue);

/// <summary>Consumo de la oficina como cliente de TaxOffix; sin datos de sus clientes.</summary>
public sealed record TenantNearQuotaLimitResponse(Guid TenantId, long Used, long Limit, decimal Percent, string Mode);

/// <summary>Lee el consumo de una clave en todas las oficinas con suscripción. Cruza oficinas a propósito.</summary>
public interface IQuotaUsageAcrossTenants
{
    Task<IReadOnlyList<TenantQuotaUsage>> ListLatestUsageAsync(string key, CancellationToken ct = default);

    // V2-F9-L02 (uso global): el consumo de varias claves sin topes, en una sola lectura.
    Task<IReadOnlyDictionary<string, IReadOnlyList<TenantKeyUsage>>> ListLatestUsedAsync(
        IReadOnlyCollection<string> keys,
        CancellationToken ct = default
    );

    // V2-F9-L02 (uso global): el tope efectivo de una clave solo para las oficinas de la página.
    Task<IReadOnlyDictionary<Guid, string?>> ListEffectiveValuesAsync(
        string key,
        IReadOnlyCollection<Guid> tenantIds,
        CancellationToken ct = default
    );
}

/// <summary>Último consumo de una clave en una oficina, sin su tope.</summary>
public sealed record TenantKeyUsage(Guid TenantId, long Used);

public static class ListTenantsNearQuotaLimitHandler
{
    public static async Task<Result<PagedResult<TenantNearQuotaLimitResponse>>> Handle(
        ListTenantsNearQuotaLimitQuery query,
        IQuotaUsageAcrossTenants usage,
        IQuotaEnforcementModeRepository modes,
        CancellationToken ct
    )
    {
        var key = query.Key?.Trim() ?? string.Empty;
        var descriptor = EntitlementKeyRegistry.Find(key);
        if (
            descriptor is null
            || descriptor.Kind == EntitlementKind.Feature
            || descriptor.AddOnRule == EntitlementAddOnRule.NotSold
        )
            return Result.Failure<PagedResult<TenantNearQuotaLimitResponse>>(
                new Error("Quota.KeyNotSellable", "Choose a sellable quota key.").WithParams(("key", key))
            );
        if (query.ThresholdPct is < 1 or > 100)
            return Result.Failure<PagedResult<TenantNearQuotaLimitResponse>>(
                new Error("Quota.InvalidThreshold", "The threshold must be between 1 and 100 percent.")
            );

        var (page, size) = AdminPaging.Normalize(query.Page, query.PageSize);
        var known = await ListQuotaEnforcementModesHandler.ModesByKeyAsync(modes, ct);
        var hasMode = known.TryGetValue(key, out var state);
        // Modo Off: la clave no cuenta, ninguna oficina aparece.
        if (hasMode && state == QuotaEnforcementState.Off)
            return Result.Success(new PagedResult<TenantNearQuotaLimitResponse>([], page, size, 0));

        var mode = hasMode ? state.ToString() : QuotaAddOnPublicationPolicy.UnknownMode;
        var near = new List<TenantNearQuotaLimitResponse>();
        foreach (var row in await usage.ListLatestUsageAsync(key, ct))
        {
            if (row.TenantId == PlatformTenant.Id)
                continue;
            // Ilimitado, sin configurar o tope 0: sin porcentaje, la oficina no aparece.
            var value = EntitlementValue.Parse(row.EffectiveValue);
            if (value.IsFailure || value.Value.State != EntitlementValueState.Limited || value.Value.Limit is not > 0)
                continue;

            var limit = value.Value.Limit.Value;
            var percent = Math.Round(row.Used * 100m / limit, 2);
            if (percent >= query.ThresholdPct)
                near.Add(new TenantNearQuotaLimitResponse(row.TenantId, row.Used, limit, percent, mode));
        }

        var items = near.OrderByDescending(r => r.Percent)
            .ThenBy(r => r.TenantId)
            .Skip((page - 1) * size)
            .Take(size)
            .ToList();
        return Result.Success(new PagedResult<TenantNearQuotaLimitResponse>(items, page, size, near.Count));
    }
}
