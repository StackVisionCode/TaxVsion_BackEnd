using BuildingBlocks.Results;
using TaxVision.Subscription.Application.Catalog.Audit;
using TaxVision.Subscription.Domain.Plans;

namespace TaxVision.Subscription.Application.Catalog.Revisions;

/// <summary>
/// Almacenamiento por plan (pedido del 2026-11-29): Enterprise 5 GB, Pro 3 GB, Starter 2 GB. Solo cambia
/// <c>storage.max_bytes</c>; lo demás se copia de la edición vigente. Quien ya es cliente conserva su edición hasta
/// que una migración de suscriptores lo mueva. Idempotente.
/// </summary>
public sealed class PlanStorageRebaselineRevision : ICatalogRevision
{
    private const long GiB = 1024L * 1024 * 1024;

    private static readonly Target[] Targets =
    [
        new("enterprise", StorageBytes: 5 * GiB),
        new("pro", StorageBytes: 3 * GiB),
        new("starter", StorageBytes: 2 * GiB),
    ];

    public string Id => "2026-11-29-plan-storage-5-3-2";

    public string Description => "Set plan storage to 5 GB (Enterprise), 3 GB (Pro) and 2 GB (Starter).";

    public async Task<Result<string>> ApplyAsync(CatalogRevisionContext context, CancellationToken ct)
    {
        var plans = await LoadTargetsAsync(context, ct);

        var missing = Targets.FirstOrDefault(target => !plans.ContainsKey(target.Code));
        if (missing is not null)
            return Fail("CatalogRevision.PlanMissing", $"Plan '{missing.Code}' does not exist.");

        // Se valida todo antes de tocar nada.
        var unpublished = Targets.FirstOrDefault(target => plans[target.Code].GetPublishedVersion() is null);
        if (unpublished is not null)
            return Fail("CatalogRevision.NoPublishedVersion", $"Plan '{unpublished.Code}' has no published edition.");

        var changes = new List<string>();
        foreach (var target in Targets)
        {
            var changed = await ReviseAsync(plans[target.Code], target, context, ct);
            if (changed.IsFailure)
                return changed;
            changes.Add($"{target.Code}: {changed.Value}");
        }

        return Result.Success(string.Join("; ", changes));
    }

    private static async Task<Dictionary<string, SubscriptionPlan>> LoadTargetsAsync(
        CatalogRevisionContext context,
        CancellationToken ct
    )
    {
        var plans = new Dictionary<string, SubscriptionPlan>(StringComparer.Ordinal);
        foreach (var listed in await context.Plans.GetAllAsync(ct))
        {
            if (Targets.All(target => target.Code != listed.Code.Value))
                continue;
            var tracked = await context.Plans.GetByIdForUpdateAsync(listed.Id, ct);
            if (tracked is not null)
                plans[tracked.Code.Value] = tracked;
        }

        return plans;
    }

    private static async Task<Result<string>> ReviseAsync(
        SubscriptionPlan plan,
        Target target,
        CatalogRevisionContext context,
        CancellationToken ct
    )
    {
        var before = CatalogAuditViews.Of(plan);
        var terms = CommercialTerms.Of(plan.GetPublishedVersion()!).WithStorageMaxBytes(target.StorageBytes);
        var revised = plan.ReviseCommercialTerms(terms, CatalogRevisionContext.DeployActor, context.NowUtc);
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
            revised.Value ? $"edition v{plan.GetPublishedVersion()!.VersionNumber}" : "storage already current"
        );
    }

    private static Result<string> Fail(string code, string message) => Result.Failure<string>(new Error(code, message));

    private sealed record Target(string Code, long StorageBytes);
}
