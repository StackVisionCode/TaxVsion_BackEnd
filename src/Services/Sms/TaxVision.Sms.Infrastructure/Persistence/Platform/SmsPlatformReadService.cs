using Microsoft.EntityFrameworkCore;
using TaxVision.Sms.Application.Platform;
using TaxVision.Sms.Domain.Messages;
using TaxVision.Sms.Domain.OptOut;

namespace TaxVision.Sms.Infrastructure.Persistence.Platform;

/// <summary>
/// V2-F8-L08: lectura de plataforma (cross-tenant, por eso <c>IgnoreQueryFilters</c>). Solo conteos agrupados; nunca
/// se proyecta el número, el cuerpo, el nombre ni el cliente.
/// </summary>
public sealed class SmsPlatformReadService(SmsDbContext db) : ISmsPlatformReadService
{
    // Mismo prefijo que pone CampaignSmsDispatchConsumer.
    private const string CampaignPrefix = "campaign:";
    private const string UsdCurrency = "USD";

    public async Task<SmsPlatformSummary> GetPlatformSummaryAsync(
        DateTime fromUtc,
        DateTime toUtc,
        int top,
        CancellationToken ct
    )
    {
        var counts = await CountsByTenantAsync(null, fromUtc, toUtc, ct);
        var optOuts = await OptOutsByTenantAsync(null, ct);

        var tenants = counts
            .Keys.Concat(optOuts.Keys)
            .Distinct()
            .Select(id => new TenantSmsUsage(
                id,
                counts.GetValueOrDefault(id) ?? SmsCounts.Empty,
                optOuts.GetValueOrDefault(id)
            ))
            .ToList();

        return new SmsPlatformSummary(
            fromUtc,
            toUtc,
            tenants.Select(t => t.Counts).Aggregate(SmsCounts.Empty, Add),
            tenants.Sum(t => t.OptOuts),
            tenants
                .OrderByDescending(t => t.Counts.Total)
                .ThenByDescending(t => t.OptOuts)
                .ThenBy(t => t.TenantId)
                .Take(top)
                .ToList()
        );
    }

    public async Task<TenantSmsSummary> GetTenantSummaryAsync(
        Guid tenantId,
        DateTime fromUtc,
        DateTime toUtc,
        CancellationToken ct
    )
    {
        var counts = await CountsByTenantAsync(tenantId, fromUtc, toUtc, ct);
        var optOuts = await OptOutsByTenantAsync(tenantId, ct);
        return new TenantSmsSummary(
            tenantId,
            fromUtc,
            toUtc,
            counts.GetValueOrDefault(tenantId) ?? SmsCounts.Empty,
            optOuts.GetValueOrDefault(tenantId)
        );
    }

    private async Task<Dictionary<Guid, SmsCounts>> CountsByTenantAsync(
        Guid? tenantId,
        DateTime fromUtc,
        DateTime toUtc,
        CancellationToken ct
    )
    {
        var messages = db
            .SmsMessages.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(m => m.CreatedAtUtc >= fromUtc && m.CreatedAtUtc < toUtc);
        if (tenantId is { } id)
            messages = messages.Where(m => m.TenantId == id);

        var rows = await messages
            .GroupBy(m => m.TenantId)
            .Select(g => new
            {
                TenantId = g.Key,
                Total = g.Count(),
                Pending = g.Count(m => m.Status == SmsMessageStatus.Pending),
                Accepted = g.Count(m => m.Status == SmsMessageStatus.Accepted),
                Delivered = g.Count(m => m.Status == SmsMessageStatus.Delivered),
                Failed = g.Count(m => m.Status == SmsMessageStatus.Failed),
                Undeliverable = g.Count(m => m.Status == SmsMessageStatus.Undeliverable),
                Suppressed = g.Count(m => m.Status == SmsMessageStatus.Suppressed),
                OutcomeUnknown = g.Count(m => m.Status == SmsMessageStatus.OutcomeUnknown),
                Campaign = g.Count(m => m.SourceContext != null && m.SourceContext.StartsWith(CampaignPrefix)),
                Staff = g.Count(m =>
                    m.SentByUserId != null && !(m.SourceContext != null && m.SourceContext.StartsWith(CampaignPrefix))
                ),
                System = g.Count(m =>
                    m.SentByUserId == null && !(m.SourceContext != null && m.SourceContext.StartsWith(CampaignPrefix))
                ),
                Charged = g.Count(m => m.WalletCharged),
                // Solo cuesta lo que salió al proveedor (tiene id del proveedor).
                Segments = g.Sum(m => m.ProviderMessageId != null ? m.Segments ?? 0 : 0),
                Estimated = g.Sum(m => m.ProviderMessageId != null ? m.EstimatedCostUsd ?? 0m : 0m),
                Actual = g.Sum(m =>
                    m.ProviderMessageId != null && m.ProviderCostCurrency == UsdCurrency ? m.ProviderCost ?? 0m : 0m
                ),
            })
            .ToListAsync(ct);

        return rows.ToDictionary(
            r => r.TenantId,
            r => new SmsCounts(
                r.Total,
                r.Pending,
                r.Accepted,
                r.Delivered,
                r.Failed,
                r.Undeliverable,
                r.Suppressed,
                r.OutcomeUnknown,
                r.System,
                r.Staff,
                r.Campaign,
                r.Charged,
                r.Segments,
                r.Estimated,
                r.Actual
            )
        );
    }

    private async Task<Dictionary<Guid, int>> OptOutsByTenantAsync(Guid? tenantId, CancellationToken ct)
    {
        var optOuts = db
            .SmsOptOuts.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(o => o.Status == SmsOptOutStatus.OptedOut);
        if (tenantId is { } id)
            optOuts = optOuts.Where(o => o.TenantId == id);

        return await optOuts
            .GroupBy(o => o.TenantId)
            .Select(g => new { TenantId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.TenantId, x => x.Count, ct);
    }

    private static SmsCounts Add(SmsCounts a, SmsCounts b) =>
        new(
            a.Total + b.Total,
            a.Pending + b.Pending,
            a.Accepted + b.Accepted,
            a.Delivered + b.Delivered,
            a.Failed + b.Failed,
            a.Undeliverable + b.Undeliverable,
            a.Suppressed + b.Suppressed,
            a.OutcomeUnknown + b.OutcomeUnknown,
            a.System + b.System,
            a.Staff + b.Staff,
            a.Campaign + b.Campaign,
            a.ChargedToWallet + b.ChargedToWallet,
            a.Segments + b.Segments,
            a.EstimatedCostUsd + b.EstimatedCostUsd,
            a.ActualCostUsd + b.ActualCostUsd
        );
}
