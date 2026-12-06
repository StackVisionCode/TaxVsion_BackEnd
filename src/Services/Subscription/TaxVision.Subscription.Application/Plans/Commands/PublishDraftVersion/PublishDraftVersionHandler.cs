using BuildingBlocks.Common;
using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using Microsoft.Extensions.Logging;
using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Application.Catalog.Audit;
using TaxVision.Subscription.Application.Entitlements.Commands.RecalculateEntitlementsForPlan;
using TaxVision.Subscription.Application.Plans.Commands.PlanSales;
using TaxVision.Subscription.Application.Platform;
using TaxVision.Subscription.Domain.Catalog;
using TaxVision.Subscription.Domain.Plans;
using Wolverine;

namespace TaxVision.Subscription.Application.Plans.Commands.PublishDraftVersion;

public static class PublishDraftVersionHandler
{
    public static async Task<Result> Handle(
        PublishDraftVersionCommand command,
        IPlanRepository plans,
        PublishVersionPreviewer previewer,
        IUnitOfWork unitOfWork,
        ICatalogAuditLog audit,
        ICorrelationContext correlation,
        IMessageBus bus,
        ILogger<SubscriptionPlan> logger,
        CancellationToken ct
    )
    {
        // Invariante del caso de uso: publicar solo con la vista previa vigente.
        var confirmed = await previewer.EnsureTokenAsync(command.PlanId, command.VersionId, command.PreviewToken, ct);
        if (confirmed.IsFailure)
            return confirmed;

        var plan = await plans.GetByIdForUpdateAsync(command.PlanId, ct);
        if (plan is null)
            return Result.Failure(new Error("Plan.NotFound", "Plan not found."));

        var before = CatalogAuditViews.Of(plan);

        var nowUtc = DateTime.UtcNow;
        var publishResult = plan.PublishVersion(command.VersionId, nowUtc, command.ActorUserId, nowUtc);
        if (publishResult.IsFailure)
            return publishResult;

        var after = CatalogAuditViews.Of(plan);
        var operatorAudit = SubscriptionOperatorAudit.ForCatalog(
            PlanChange.Changed(before, after) ? command.Operator : null,
            "plan.version_published",
            CatalogAuditViews.Target(plan),
            after: new { code = plan.Code.Value, versionId = command.VersionId }
        );
        if (operatorAudit.IsFailure)
            return operatorAudit;

        await CatalogAudit.RecordIfChangedAsync(
            audit,
            CatalogAuditActor.ForUser(command.ActorUserId),
            "plan.version_published",
            CatalogAuditViews.Target(plan),
            before,
            after,
            reason: null,
            correlation.CorrelationId,
            DateTime.UtcNow,
            ct
        );
        await unitOfWork.SaveChangesAsync(ct);
        await bus.PublishAsync(new RecalculateEntitlementsForPlanCommand(command.PlanId));
        await bus.PublishAsync(
            new CatalogChangedIntegrationEvent
            {
                ChangeKind = "plan.version_published",
                EntityId = command.PlanId,
                EntityCode = plan.Code.Value,
                CorrelationId = string.Empty,
            }
        );
        await SubscriptionOperatorAudit.PublishAsync(bus, operatorAudit.Value);

        logger.LogInformation(
            "Plan {PlanId} version {VersionId} published by {ActorUserId}; mass recalculation queued, catalog change broadcast.",
            command.PlanId,
            command.VersionId,
            command.ActorUserId
        );
        return Result.Success();
    }
}
