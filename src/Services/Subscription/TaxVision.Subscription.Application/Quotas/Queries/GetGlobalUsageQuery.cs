using BuildingBlocks.Common;
using BuildingBlocks.Entitlements;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using TaxVision.Subscription.Application.Admin.Queries;

namespace TaxVision.Subscription.Application.Quotas;

/// <summary>
/// V2-F8-L11: uso global desde el libro de cuota. Totales de cada clave medida y ranking de oficinas de una clave.
/// Solo lectura; tope de 100 por página y total.
/// </summary>
public sealed record GetGlobalUsageQuery(string? Key = null, int Page = 1, int PageSize = 20);

/// <summary>Consumo de la oficina como cliente de TaxOffix; sin datos de sus clientes.</summary>
public sealed record GlobalUsageRankRow(int Rank, Guid TenantId, long Used, long? Limit, decimal? Percent);

public sealed record GlobalUsageKeyTotal(string Key, int TenantCount, long TotalUsed);

public sealed record GlobalUsageResponse(
    IReadOnlyList<GlobalUsageKeyTotal> Keys,
    string Key,
    PagedResult<GlobalUsageRankRow> Ranking
);

public static class GlobalUsageKeys
{
    // Firmas, minutos, grabación, transcripción, Push/In-App, documentos IA, buzones y almacenamiento.
    public static readonly IReadOnlyList<string> Ranked =
    [
        "signature.requests_per_period",
        "communication.max_monthly_minutes",
        "communication.recording_minutes_per_period",
        "communication.transcript_minutes_per_period",
        "campaigns.push_recipients_per_period",
        "campaigns.inapp_recipients_per_period",
        "financial.documents_per_month",
        "email.max_connected_mailboxes",
        "storage.max_bytes",
    ];
}

public static class GetGlobalUsageHandler
{
    public static async Task<Result<GlobalUsageResponse>> Handle(
        GetGlobalUsageQuery query,
        IQuotaUsageAcrossTenants usage,
        CancellationToken ct
    )
    {
        var key = string.IsNullOrWhiteSpace(query.Key) ? GlobalUsageKeys.Ranked[0] : query.Key.Trim();
        if (!GlobalUsageKeys.Ranked.Contains(key, StringComparer.Ordinal))
            return Result.Failure<GlobalUsageResponse>(
                new Error("Usage.UnknownKey", "Choose a measured usage key.").WithParams(("key", key))
            );

        var (page, size) = AdminPaging.Normalize(query.Page, query.PageSize);
        var totals = new List<GlobalUsageKeyTotal>(GlobalUsageKeys.Ranked.Count);
        IReadOnlyList<TenantKeyUsage> selected = [];
        // Una lectura del consumo de todas las claves; los topes, solo de las oficinas de la página.
        var byKey = await usage.ListLatestUsedAsync(GlobalUsageKeys.Ranked, ct);
        foreach (var ranked in GlobalUsageKeys.Ranked)
        {
            // La oficina de plataforma no cuenta en totales ni ranking.
            var rows = byKey[ranked].Where(r => r.TenantId != PlatformTenant.Id).ToList();
            totals.Add(new GlobalUsageKeyTotal(ranked, rows.Count, rows.Sum(r => r.Used)));
            if (ranked == key)
                selected = rows;
        }

        var ordered = selected.OrderByDescending(r => r.Used).ThenBy(r => r.TenantId).ToList();
        var pageRows = ordered.Skip((page - 1) * size).Take(size).ToList();
        var limits = await usage.ListEffectiveValuesAsync(key, pageRows.Select(r => r.TenantId).ToList(), ct);
        var items = pageRows
            .Select(
                (r, i) =>
                    ToRow(
                        (page - 1) * size + i + 1,
                        new TenantQuotaUsage(r.TenantId, r.Used, limits.GetValueOrDefault(r.TenantId))
                    )
            )
            .ToList();
        return Result.Success(
            new GlobalUsageResponse(totals, key, new PagedResult<GlobalUsageRankRow>(items, page, size, ordered.Count))
        );
    }

    private static GlobalUsageRankRow ToRow(int rank, TenantQuotaUsage row)
    {
        // Sin tope medible (ilimitado, sin configurar o 0): sin porcentaje.
        var value = EntitlementValue.Parse(row.EffectiveValue);
        if (value.IsFailure || value.Value.State != EntitlementValueState.Limited || value.Value.Limit is not > 0)
            return new GlobalUsageRankRow(rank, row.TenantId, row.Used, null, null);
        var limit = value.Value.Limit.Value;
        return new GlobalUsageRankRow(rank, row.TenantId, row.Used, limit, Math.Round(row.Used * 100m / limit, 2));
    }
}
