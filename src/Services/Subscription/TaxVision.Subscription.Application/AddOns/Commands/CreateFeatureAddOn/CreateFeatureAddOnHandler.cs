using BuildingBlocks.Common;
using BuildingBlocks.Entitlements;
using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Application.Catalog.Audit;
using TaxVision.Subscription.Application.Platform;
using TaxVision.Subscription.Domain.AddOns;
using TaxVision.Subscription.Domain.Catalog;
using Wolverine;
using EntitlementValueType = TaxVision.Subscription.Domain.Entitlements.EntitlementValueType;

namespace TaxVision.Subscription.Application.AddOns.Commands.CreateFeatureAddOn;

/// <summary>Alta en borrador de un add-on de feature: valida la clave en el registro, guarda, audita y avisa.</summary>
public static class CreateFeatureAddOnHandler
{
    public static async Task<Result<Guid>> Handle(
        CreateFeatureAddOnCommand command,
        IAddOnDefinitionRepository addOnDefinitions,
        IUnitOfWork unitOfWork,
        ICatalogAuditLog audit,
        ICorrelationContext correlation,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var sellable = EnsureSellableFeature(command.EntitlementKey);
        if (sellable.IsFailure)
            return Result.Failure<Guid>(sellable.Error);
        if (await addOnDefinitions.GetByCodeAsync(command.Code.Trim(), ct) is not null)
            return Result.Failure<Guid>(new Error("AddOn.CodeExists", "An add-on with this code already exists."));

        var draft = Describe(command).BuildDraft(DateTime.UtcNow);
        if (draft.IsFailure)
            return Result.Failure<Guid>(draft.Error);

        var operatorAudit = SubscriptionOperatorAudit.ForCatalog(
            command.Operator,
            "addon.created",
            CatalogAuditViews.Target(draft.Value)
        );
        if (operatorAudit.IsFailure)
            return Result.Failure<Guid>(operatorAudit.Error);

        await addOnDefinitions.AddAsync(draft.Value, ct);
        await RecordAsync(audit, command.ActorUserId, draft.Value, correlation.CorrelationId, ct);
        await unitOfWork.SaveChangesAsync(ct);
        await bus.PublishAsync(
            new CatalogChangedIntegrationEvent
            {
                ChangeKind = "addon.created",
                EntityId = draft.Value.Id,
                EntityCode = draft.Value.Code.Value,
                CorrelationId = correlation.CorrelationId,
            }
        );
        await SubscriptionOperatorAudit.PublishAsync(bus, operatorAudit.Value);
        return Result.Success(draft.Value.Id);
    }

    // La clave existe, es una feature y se vende con Or.
    private static Result EnsureSellableFeature(string key)
    {
        var descriptor = EntitlementKeyRegistry.Find(key?.Trim());
        if (descriptor is null)
            return Result.Failure(
                new Error("Entitlement.UnknownKey", "The key is not in the entitlement catalog.").WithParams(
                    ("key", key)
                )
            );
        if (descriptor.Kind != EntitlementKind.Feature)
            return Result.Failure(
                new Error("AddOn.KeyIsNotAFeature", "Only a feature can be sold as a feature add-on.").WithParams(
                    ("key", key)
                )
            );
        return descriptor.AddOnRule == EntitlementAddOnRule.Or
            ? Result.Success()
            : Result.Failure(
                new Error("AddOn.KeyIsNotSold", "This feature is not sold as an add-on.").WithParams(("key", key))
            );
    }

    private static CommercialAddOnDefinition Describe(CreateFeatureAddOnCommand command) =>
        new(
            Guid.NewGuid(),
            command.Code.Trim(),
            CommercialAddOnCatalog.FeatureCategory,
            command.EnName,
            command.EnDescription,
            command.EsName,
            command.EsDescription,
            AllowMultipleInstances: false,
            string.IsNullOrWhiteSpace(command.MutexGroup) ? null : command.MutexGroup.Trim(),
            command.MonthlyUsd,
            command.YearlyUsd,
            [
                new AddOnGrantSeed(
                    command.EntitlementKey.Trim(),
                    EntitlementValueType.Bool,
                    true.ToString(),
                    AddOnMergeStrategy.Or
                ),
            ]
        );

    private static Task RecordAsync(
        ICatalogAuditLog audit,
        Guid actorUserId,
        AddOnDefinition definition,
        string correlationId,
        CancellationToken ct
    ) =>
        CatalogAudit.RecordAsync(
            audit,
            CatalogAuditActor.ForUser(actorUserId),
            "addon.created",
            CatalogAuditViews.Target(definition),
            before: null,
            CatalogAuditViews.Of(definition),
            reason: null,
            correlationId,
            DateTime.UtcNow,
            ct
        );
}
