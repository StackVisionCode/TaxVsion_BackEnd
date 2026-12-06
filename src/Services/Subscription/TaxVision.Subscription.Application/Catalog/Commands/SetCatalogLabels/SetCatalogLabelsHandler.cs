using BuildingBlocks.Common;
using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Application.Catalog.Audit;
using TaxVision.Subscription.Application.Platform;
using TaxVision.Subscription.Domain.Catalog;
using Wolverine;

namespace TaxVision.Subscription.Application.Catalog.Commands.SetCatalogLabels;

/// <summary>Valida los textos en/es, los fija en el agregado, audita, guarda y avisa al catálogo.</summary>
public static class SetCatalogLabelsHandler
{
    public static async Task<Result> Handle(
        SetCatalogLabelsCommand command,
        IPlanRepository plans,
        IModuleRepository modules,
        IAddOnDefinitionRepository addOnDefinitions,
        IUnitOfWork unitOfWork,
        ICatalogAuditLog audit,
        ICorrelationContext correlation,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var labels = LocalizedLabel.Create(
            command.EnName,
            command.EnDescription,
            command.EsName,
            command.EsDescription
        );
        if (labels.IsFailure)
            return labels;

        var applied = command.Target switch
        {
            CatalogLabelTarget.Plan => await OnPlanAsync(command, labels.Value, plans, ct),
            CatalogLabelTarget.Module => await OnModuleAsync(command, labels.Value, modules, ct),
            _ => await OnAddOnAsync(command, labels.Value, addOnDefinitions, ct),
        };
        if (applied.IsFailure || applied.Value is null)
            return applied.IsFailure ? Result.Failure(applied.Error) : Result.Success();

        var operatorAudit = SubscriptionOperatorAudit.ForCatalog(
            command.Operator,
            "catalog.labels",
            applied.Value.Target
        );
        if (operatorAudit.IsFailure)
            return operatorAudit;

        await RecordAsync(audit, command, applied.Value, correlation.CorrelationId, ct);
        await unitOfWork.SaveChangesAsync(ct);
        await bus.PublishAsync(
            new CatalogChangedIntegrationEvent
            {
                ChangeKind = "catalog.labels",
                EntityId = applied.Value.Target.EntityId,
                EntityCode = applied.Value.Target.EntityCode,
                CorrelationId = correlation.CorrelationId,
            }
        );
        await SubscriptionOperatorAudit.PublishAsync(bus, operatorAudit.Value);
        return Result.Success();
    }

    // Lo que cambió, para la auditoría; null = ya tenía esos textos.
    private sealed record Change(CatalogAuditTarget Target, object? Before, object After);

    private static async Task<Result<Change?>> OnPlanAsync(
        SetCatalogLabelsCommand command,
        LocalizedLabel labels,
        IPlanRepository plans,
        CancellationToken ct
    )
    {
        var plan = Guid.TryParse(command.Reference, out var id) ? await plans.GetByIdForUpdateAsync(id, ct) : null;
        if (plan is null)
            return Result.Failure<Change?>(new Error("Plan.NotFound", "Plan not found."));
        var before = plan.Labels;
        return plan.SetLabels(labels, command.ActorUserId, DateTime.UtcNow)
            ? Result.Success<Change?>(new Change(CatalogAuditViews.Target(plan), before, labels))
            : Result.Success<Change?>(null);
    }

    private static async Task<Result<Change?>> OnModuleAsync(
        SetCatalogLabelsCommand command,
        LocalizedLabel labels,
        IModuleRepository modules,
        CancellationToken ct
    )
    {
        var module = await modules.GetByCodeForUpdateAsync(command.Reference.Trim().ToLowerInvariant(), ct);
        if (module is null)
            return Result.Failure<Change?>(new Error("Module.NotFound", "Module not found."));
        var before = module.Labels;
        return module.SetLabels(labels)
            ? Result.Success<Change?>(new Change(CatalogAuditViews.Target(module), before, labels))
            : Result.Success<Change?>(null);
    }

    private static async Task<Result<Change?>> OnAddOnAsync(
        SetCatalogLabelsCommand command,
        LocalizedLabel labels,
        IAddOnDefinitionRepository addOnDefinitions,
        CancellationToken ct
    )
    {
        var definition = Guid.TryParse(command.Reference, out var id)
            ? await addOnDefinitions.GetByIdForUpdateAsync(id, ct)
            : null;
        if (definition is null)
            return Result.Failure<Change?>(new Error("AddOn.NotFound", "Add-on does not exist."));
        var before = definition.Labels;
        return definition.SetLabels(labels, command.ActorUserId, DateTime.UtcNow)
            ? Result.Success<Change?>(new Change(CatalogAuditViews.Target(definition), before, labels))
            : Result.Success<Change?>(null);
    }

    private static Task RecordAsync(
        ICatalogAuditLog audit,
        SetCatalogLabelsCommand command,
        Change change,
        string correlationId,
        CancellationToken ct
    ) =>
        CatalogAudit.RecordAsync(
            audit,
            CatalogAuditActor.ForUser(command.ActorUserId),
            "catalog.labels",
            change.Target,
            change.Before,
            change.After,
            reason: null,
            correlationId,
            DateTime.UtcNow,
            ct
        );
}
