using BuildingBlocks.Results;
using TaxVision.Subscription.Application.Catalog.Audit;
using TaxVision.Subscription.Application.Common;
using TaxVision.Subscription.Domain.Entitlements;
using TaxVision.Subscription.Domain.Plans;
using TaxVision.Subscription.Domain.Subscriptions;

namespace TaxVision.Subscription.Application.Catalog.Revisions;

/// <summary>
/// Decisión del dueño (2026-11-30): Starter no trae el portal web del cliente. Publica una edición igual a la vigente
/// sin el portal y pasa a ella a las oficinas de la edición reemplazada (mismos términos). Idempotente.
/// </summary>
public sealed class StarterWithoutClientPortalRevision : ICatalogRevision
{
    private static readonly EntitlementSeed[] Targets =
    [
        new(ApplicationAccessEntitlementCatalog.ClientPortal, EntitlementValueType.Bool, false.ToString()),
    ];

    public string Id => "2026-11-30-starter-without-client-portal";

    public string Description => "Remove the client web portal from Starter and move its current offices.";

    public async Task<Result<string>> ApplyAsync(CatalogRevisionContext context, CancellationToken ct)
    {
        var listed = (await context.Plans.GetAllAsync(ct)).FirstOrDefault(plan => plan.Code.Value == "starter");
        var plan = listed is null ? null : await context.Plans.GetByIdForUpdateAsync(listed.Id, ct);
        if (plan?.GetPublishedVersion() is not { } previous)
            return Result.Success("starter: no published edition");
        if (plan.PublishedEditionDefines(Targets))
            return Result.Success("starter: already current");
        if (plan.HasDraftEdition)
            return Result.Success("starter: another draft pending; left alone");

        var before = CatalogAuditViews.Of(plan);
        var draft = plan.PrepareDraftEdition(Targets, CatalogRevisionContext.DeployActor, context.NowUtc);
        if (draft.IsFailure)
            return Result.Failure<string>(draft.Error);
        var published = plan.PublishVersion(
            draft.Value.Id,
            context.NowUtc,
            CatalogRevisionContext.DeployActor,
            context.NowUtc
        );
        if (published.IsFailure)
            return Result.Failure<string>(published.Error);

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

        // PW-03: a quien pierde algo no se le mueve hoy; queda con 30 días de aviso.
        var moves = await RevisionOfficeMoves.MoveAsync(
            plan,
            previous.Id,
            draft.Value.Id,
            "Client portal",
            Id,
            context,
            ct
        );
        if (moves.IsFailure)
            return Result.Failure<string>(moves.Error);
        return Result.Success($"starter: edition v{draft.Value.VersionNumber}, {moves.Value}");
    }
}
