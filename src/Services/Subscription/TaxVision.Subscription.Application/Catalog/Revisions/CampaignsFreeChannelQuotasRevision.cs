using BuildingBlocks.Results;
using TaxVision.Subscription.Application.Catalog.Audit;
using TaxVision.Subscription.Domain.Plans;

namespace TaxVision.Subscription.Application.Catalog.Revisions;

/// <summary>
/// CMP-013 (2026-11-29): destinatarios de Push e In-App por mes en cada plan (Enterprise 100 000, Pro 25 000,
/// Starter 5 000) y dos campañas gratuitas a la vez. Solo cambian las claves <c>campaigns.*</c>; lo demás se copia de
/// la edición vigente. Quien ya es cliente conserva su edición (y el valor de plataforma) hasta que una migración de
/// suscriptores lo mueva. Un plan que el catálogo no tiene se salta. Idempotente.
/// </summary>
public sealed class CampaignsFreeChannelQuotasRevision : ICatalogRevision
{
    private static readonly Target[] Targets =
    [
        new("enterprise", Recipients: 100_000, ConcurrentRuns: 2),
        new("pro", Recipients: 25_000, ConcurrentRuns: 2),
        new("starter", Recipients: 5_000, ConcurrentRuns: 2),
    ];

    public string Id => "2026-11-29-campaigns-free-channel-quotas";

    public string Description =>
        "Set free push and in-app recipients per month to 100,000 (Enterprise), 25,000 (Pro) and 5,000 (Starter).";

    public async Task<Result<string>> ApplyAsync(CatalogRevisionContext context, CancellationToken ct)
    {
        var changes = new List<string>();
        foreach (var listed in await context.Plans.GetAllAsync(ct))
        {
            var target = Array.Find(Targets, t => t.Code == listed.Code.Value);
            if (target is null)
                continue;
            var plan = await context.Plans.GetByIdForUpdateAsync(listed.Id, ct);
            if (plan?.GetPublishedVersion() is null)
                continue;

            var changed = await ReviseAsync(plan, target, context, ct);
            if (changed.IsFailure)
                return changed;
            changes.Add($"{target.Code}: {changed.Value}");
        }

        return Result.Success(changes.Count == 0 ? "no catalog plan" : string.Join("; ", changes));
    }

    private static async Task<Result<string>> ReviseAsync(
        SubscriptionPlan plan,
        Target target,
        CatalogRevisionContext context,
        CancellationToken ct
    )
    {
        var before = CatalogAuditViews.Of(plan);
        var revised = plan.RevisePlatformEntitlements(
            CampaignsEntitlementCatalog.For(target.Recipients, target.ConcurrentRuns),
            CatalogRevisionContext.DeployActor,
            context.NowUtc
        );
        if (revised.IsFailure)
            return Result.Failure<string>(revised.Error);

        await CatalogAudit.RecordIfChangedAsync(
            context.CatalogAudit,
            context.Actor,
            "catalog.revision",
            CatalogAuditViews.Target(plan),
            before,
            CatalogAuditViews.Of(plan),
            reason: context.CorrelationId,
            context.CorrelationId,
            context.NowUtc,
            ct
        );

        return Result.Success(
            revised.Value ? $"edition v{plan.GetPublishedVersion()!.VersionNumber}" : "campaign quotas already current"
        );
    }

    private sealed record Target(string Code, int Recipients, int ConcurrentRuns);
}
