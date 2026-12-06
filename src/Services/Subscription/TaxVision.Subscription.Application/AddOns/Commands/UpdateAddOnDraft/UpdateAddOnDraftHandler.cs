using BuildingBlocks.Common;
using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Application.Catalog.Audit;
using TaxVision.Subscription.Application.Platform;
using TaxVision.Subscription.Domain.AddOns;
using TaxVision.Subscription.Domain.Catalog;
using Wolverine;

namespace TaxVision.Subscription.Application.AddOns.Commands.UpdateAddOnDraft;

/// <summary>Aplica los ajustes al borrador, audita antes y después, guarda y después avisa.</summary>
public static class UpdateAddOnDraftHandler
{
    public static async Task<Result> Handle(
        UpdateAddOnDraftCommand command,
        IAddOnDefinitionRepository addOnDefinitions,
        IUnitOfWork unitOfWork,
        ICatalogAuditLog audit,
        ICorrelationContext correlation,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var definition = await addOnDefinitions.GetByIdForUpdateAsync(command.AddOnDefinitionId, ct);
        if (definition is null)
            return Result.Failure(new Error("AddOn.NotFound", "Add-on does not exist."));
        if (string.Equals(definition.Category, "module", StringComparison.OrdinalIgnoreCase))
            return Result.Failure(
                new Error("Module.ManagedByCatalog", "Module add-ons are managed by the module catalog.")
            );

        var before = View(definition);
        var nowUtc = DateTime.UtcNow;
        var changed = Apply(definition, command, nowUtc);
        if (changed.IsFailure)
            return changed;

        var operatorAudit = SubscriptionOperatorAudit.ForCatalog(
            command.Operator,
            "addon.draft_updated",
            CatalogAuditViews.Target(definition)
        );
        if (operatorAudit.IsFailure)
            return operatorAudit;

        await CatalogAudit.RecordAsync(
            audit,
            CatalogAuditActor.ForUser(command.ActorUserId),
            "addon.draft_updated",
            CatalogAuditViews.Target(definition),
            before,
            View(definition),
            reason: null,
            correlation.CorrelationId,
            nowUtc,
            ct
        );
        await unitOfWork.SaveChangesAsync(ct);
        await bus.PublishAsync(
            new CatalogChangedIntegrationEvent
            {
                ChangeKind = "addon.draft_updated",
                EntityId = definition.Id,
                EntityCode = definition.Code.Value,
                CorrelationId = correlation.CorrelationId,
            }
        );
        await SubscriptionOperatorAudit.PublishAsync(bus, operatorAudit.Value);
        return Result.Success();
    }

    private static Result Apply(AddOnDefinition definition, UpdateAddOnDraftCommand command, DateTime nowUtc)
    {
        var prerequisites = AddOnPrerequisiteSet.Create(command.PrerequisitesAllOf, command.PrerequisitesAnyOf);
        if (prerequisites.IsFailure)
            return prerequisites;
        var settings = new AddOnDraftSettings(
            command.AllowMultipleInstances,
            command.MaxQuantityPerPurchase,
            Trimmed(command.MutexGroup),
            prerequisites.Value,
            Trimmed(command.DisplayCategory),
            command.SortOrder
        );
        var configured = definition.ConfigureDraft(settings, command.ActorUserId, nowUtc);
        if (configured.IsFailure || string.IsNullOrWhiteSpace(command.GrantAmount))
            return configured;

        var key = Trimmed(command.GrantKey) ?? SingleGrantKey(definition);
        return key is null
            ? Result.Failure(
                new Error("AddOn.GrantKeyRequired", "Say which key's amount changes: the add-on grants several.")
            )
            : definition.ChangeGrantAmount(key, command.GrantAmount.Trim(), command.ActorUserId, nowUtc);
    }

    private static string? SingleGrantKey(AddOnDefinition definition) =>
        definition.Entitlements.Count == 1 ? definition.Entitlements.First().Key.Value : null;

    // Lo que se puede editar en un borrador, para el antes y el después de la auditoría.
    private static object View(AddOnDefinition definition) =>
        new
        {
            Code = definition.Code.Value,
            definition.Status,
            definition.AllowMultipleInstances,
            definition.MaxQuantityPerPurchase,
            definition.MutexGroup,
            Prerequisites = new { definition.Prerequisites.AllOf, definition.Prerequisites.AnyOf },
            definition.DisplayCategory,
            definition.SortOrder,
            Grants = definition.Entitlements.Select(e => new { Key = e.Key.Value, e.Value }).ToArray(),
        };

    private static string? Trimmed(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
