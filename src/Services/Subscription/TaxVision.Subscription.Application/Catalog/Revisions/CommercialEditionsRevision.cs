using BuildingBlocks.Results;
using TaxVision.Subscription.Application.Catalog.Audit;
using TaxVision.Subscription.Domain.Plans;

namespace TaxVision.Subscription.Application.Catalog.Revisions;

/// <summary>
/// Inv. 04 F8 (COM-008/010/011/015/016; decisión del dueño COM-F8-PUB 2026-11-30): publica al desplegar la edición nueva
/// de Enterprise, Pro y Starter con la matriz comercial aprobada (<see cref="CommercialEditionMatrix"/>). Publicar no
/// mueve a nadie (se mueve con una migración de suscriptores) ni pone a la venta Pro o Starter. Copia precios y términos
/// de la edición publicada. Un borrador con la matriz que dejó una corrida anterior se publica tal cual; un plan que ya
/// tiene esos valores (Enterprise) o un borrador ajeno se salta y se anota. Idempotente.
/// </summary>
public sealed class CommercialEditionsRevision : ICatalogRevision
{
    /// <summary>Las claves de la edición nueva de cada plan de la matriz; null si el plan no está en ella.</summary>
    public static IReadOnlyCollection<EntitlementSeed>? MatrixFor(string planCode) =>
        planCode switch
        {
            "enterprise" => CommercialEditionMatrix.Enterprise,
            "pro" => CommercialEditionMatrix.Pro,
            "starter" => CommercialEditionMatrix.Starter,
            _ => null,
        };

    public string Id => "2026-11-30-commercial-editions-published";

    public string Description =>
        "Publish new editions of Enterprise, Pro and Starter with the approved commercial matrix, moving nobody.";

    public async Task<Result<string>> ApplyAsync(CatalogRevisionContext context, CancellationToken ct)
    {
        var changes = new List<string>();
        foreach (var listed in await context.Plans.GetAllAsync(ct))
        {
            var targets = MatrixFor(listed.Code.Value);
            if (targets is null)
                continue;
            var plan = await context.Plans.GetByIdForUpdateAsync(listed.Id, ct);
            if (plan is null)
                continue;

            var prepared = await PublishAsync(plan, targets, context, ct);
            if (prepared.IsFailure)
                return prepared;
            changes.Add($"{plan.Code.Value}: {prepared.Value}");
        }

        return Result.Success(changes.Count == 0 ? "no catalog plan" : string.Join("; ", changes));
    }

    private static async Task<Result<string>> PublishAsync(
        SubscriptionPlan plan,
        IReadOnlyCollection<EntitlementSeed> targets,
        CatalogRevisionContext context,
        CancellationToken ct
    )
    {
        if (plan.GetPublishedVersion() is null)
            return Result.Success("no published edition");
        if (plan.PublishedEditionDefines(targets))
            return Result.Success("published edition already current");
        var pending = plan.FindDraftEditionDefining(targets);
        if (pending is null && plan.HasDraftEdition)
            return Result.Success("another draft pending; left alone");

        var before = CatalogAuditViews.Of(plan);
        var edition = PublishEdition(plan, pending, targets, context.NowUtc);
        if (edition.IsFailure)
            return Result.Failure<string>(edition.Error);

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
        return Result.Success($"published edition v{edition.Value.VersionNumber}");
    }

    // Publica el borrador pendiente con la matriz, o uno nuevo. La venta y las oficinas no cambian.
    private static Result<SubscriptionPlanVersion> PublishEdition(
        SubscriptionPlan plan,
        SubscriptionPlanVersion? pending,
        IReadOnlyCollection<EntitlementSeed> targets,
        DateTime nowUtc
    )
    {
        var draft = pending is null
            ? plan.PrepareDraftEdition(targets, CatalogRevisionContext.DeployActor, nowUtc)
            : Result.Success(pending);
        if (draft.IsFailure)
            return draft;
        var published = plan.PublishVersion(draft.Value.Id, nowUtc, CatalogRevisionContext.DeployActor, nowUtc);
        return published.IsFailure ? Result.Failure<SubscriptionPlanVersion>(published.Error) : draft;
    }
}
