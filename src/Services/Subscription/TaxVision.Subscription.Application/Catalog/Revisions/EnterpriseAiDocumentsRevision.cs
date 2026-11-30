using BuildingBlocks.Entitlements;
using BuildingBlocks.Results;
using TaxVision.Subscription.Application.Catalog.Audit;
using TaxVision.Subscription.Application.Common;
using TaxVision.Subscription.Domain.Entitlements;
using TaxVision.Subscription.Domain.Plans;
using TaxVision.Subscription.Domain.Subscriptions;

namespace TaxVision.Subscription.Application.Catalog.Revisions;

/// <summary>
/// Decisión del dueño (2026-11-30): Enterprise incluye documentos con IA ilimitados, así que el add-on sale como
/// incluido y no se vende a Enterprise. Publica una edición igual a la vigente con ese valor. Solo suma, así que las oficinas de la edición anterior pasan a la nueva.
/// Idempotente.
/// </summary>
public sealed class EnterpriseAiDocumentsRevision : ICatalogRevision
{
    public const string DocumentsPerMonth = EntitlementValue.UnlimitedLiteral;

    private static readonly EntitlementSeed[] Targets =
    [
        new(FinancialInsightsEntitlementCatalog.DocumentsPerMonth, EntitlementValueType.Int, DocumentsPerMonth),
    ];

    public string Id => "2026-11-30-enterprise-ai-documents-unlimited";

    public string Description => "Include unlimited AI documents in Enterprise and move its current offices.";

    public async Task<Result<string>> ApplyAsync(CatalogRevisionContext context, CancellationToken ct)
    {
        var listed = (await context.Plans.GetAllAsync(ct)).FirstOrDefault(plan => plan.Code.Value == "enterprise");
        var plan = listed is null ? null : await context.Plans.GetByIdForUpdateAsync(listed.Id, ct);
        if (plan?.GetPublishedVersion() is not { } previous)
            return Result.Success("enterprise: no published edition");
        if (plan.PublishedEditionDefines(Targets))
            return Result.Success("enterprise: already current");
        if (plan.HasDraftEdition)
            return Result.Success("enterprise: another draft pending; left alone");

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

        var moved = await MoveOfficesAsync(plan, previous.Id, draft.Value.Id, context, ct);
        return Result.Success($"enterprise: edition v{draft.Value.VersionNumber}, moved {moved}");
    }

    // Solo las oficinas de la edición que se reemplazó: la nueva es igual salvo por más documentos.
    private static async Task<int> MoveOfficesAsync(
        SubscriptionPlan plan,
        Guid from,
        Guid to,
        CatalogRevisionContext context,
        CancellationToken ct
    )
    {
        var moved = 0;
        foreach (var subscription in await context.Subscriptions.ListByPlanAcrossTenantsAsync(plan.Id, ct))
        {
            if (subscription.PlanVersionId != from)
                continue;
            if (
                subscription
                    .RebaselineVersion(plan, to, "AI documents", CatalogRevisionContext.DeployActor, context.NowUtc)
                    .IsFailure
            )
                continue;

            moved++;
            await AuditEntryFactory.AppendAsync(
                context.TenantAudit,
                subscription.TenantId,
                nameof(TenantSubscription),
                subscription.Id,
                "subscription.version_rebaselined",
                CatalogRevisionContext.DeployActor,
                context.CorrelationId,
                new { PlanCode = plan.Code.Value, PlanVersionId = from },
                new { PlanCode = plan.Code.Value, PlanVersionId = to },
                context.CorrelationId,
                context.NowUtc,
                ct
            );
        }
        return moved;
    }
}
