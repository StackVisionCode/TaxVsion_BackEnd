using System.Globalization;
using BuildingBlocks.Results;
using TaxVision.Subscription.Application.Catalog.Audit;
using TaxVision.Subscription.Application.Common;
using TaxVision.Subscription.Domain.Entitlements;
using TaxVision.Subscription.Domain.Plans;
using TaxVision.Subscription.Domain.Subscriptions;

namespace TaxVision.Subscription.Application.Catalog.Revisions;

/// <summary>
/// Decisión del dueño (2026-12-01): Enterprise deja la grabación y la transcripción ilimitadas y pasa a 3000 y 1800
/// minutos al mes (el valor de plataforma). Publica una edición igual a la vigente con esos valores y pasa a ella a las
/// oficinas de la edición reemplazada. Sin ilimitado, los add-ons de minutos se ofrecen a Enterprise. Corre también en
/// producción. Idempotente.
/// </summary>
public sealed class EnterpriseRecordingMinutesRevision : ICatalogRevision
{
    private static readonly EntitlementSeed[] Targets =
    [
        new(
            CommunicationEntitlementCatalog.RecordingMinutesPerPeriod,
            EntitlementValueType.Int,
            CommunicationEntitlementCatalog.EnterpriseRecordingMinutes.ToString(CultureInfo.InvariantCulture)
        ),
        new(
            CommunicationEntitlementCatalog.TranscriptMinutesPerPeriod,
            EntitlementValueType.Int,
            CommunicationEntitlementCatalog.EnterpriseTranscriptMinutes.ToString(CultureInfo.InvariantCulture)
        ),
    ];

    public string Id => "2026-12-01-enterprise-recording-minutes";

    public string Description =>
        "Give Enterprise 3000 recording and 1800 transcription minutes a month and move its current offices.";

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

    // Solo las oficinas de la edición reemplazada: la nueva es igual salvo por los minutos de grabación y transcripción.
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
                    .RebaselineVersion(
                        plan,
                        to,
                        "Recording and transcription minutes",
                        CatalogRevisionContext.DeployActor,
                        context.NowUtc
                    )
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
