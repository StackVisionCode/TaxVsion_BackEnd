using BuildingBlocks.Common;
using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Application.Catalog.Audit;
using TaxVision.Subscription.Application.Platform;
using TaxVision.Subscription.Domain.AddOns;
using TaxVision.Subscription.Domain.Catalog;
using TaxVision.Subscription.Domain.ValueObjects;
using Wolverine;

namespace TaxVision.Subscription.Application.AddOns.Commands.CreateQuotaAddOn;

/// <summary>Alta en borrador de un add-on de cuota: valida contra el registro, guarda, audita y después avisa.</summary>
public static class CreateQuotaAddOnHandler
{
    public static async Task<Result<Guid>> Handle(
        CreateQuotaAddOnCommand command,
        IAddOnDefinitionRepository addOnDefinitions,
        IUnitOfWork unitOfWork,
        ICatalogAuditLog audit,
        ICorrelationContext correlation,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var code = command.Code?.Trim() ?? string.Empty;
        if (await addOnDefinitions.GetByCodeAsync(code, ct) is not null)
            return Result.Failure<Guid>(new Error("AddOn.CodeExists", "An add-on with this code already exists."));

        var draft = Build(command, code);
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
        await CatalogAudit.RecordAsync(
            audit,
            CatalogAuditActor.ForUser(command.ActorUserId),
            "addon.created",
            CatalogAuditViews.Target(draft.Value),
            before: null,
            CatalogAuditViews.Of(draft.Value),
            reason: null,
            correlation.CorrelationId,
            DateTime.UtcNow,
            ct
        );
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

    // Lo que concede validado contra el registro, precios, textos y cómo se vende.
    private static Result<AddOnDefinition> Build(CreateQuotaAddOnCommand command, string code)
    {
        var addOnCode = AddOnCode.Create(code);
        if (addOnCode.IsFailure)
            return Result.Failure<AddOnDefinition>(addOnCode.Error);
        var grant = QuotaAddOnGrantRules.Resolve(
            command.EntitlementKey,
            command.ValueType,
            command.MergeStrategy,
            command.EntitlementAmount
        );
        if (grant.IsFailure)
            return Result.Failure<AddOnDefinition>(grant.Error);
        var prerequisites = AddOnPrerequisiteSet.Create(command.PrerequisitesAllOf, command.PrerequisitesAnyOf);
        if (prerequisites.IsFailure)
            return Result.Failure<AddOnDefinition>(prerequisites.Error);

        var nowUtc = DateTime.UtcNow;
        var created = AddOnDefinition.Create(
            addOnCode.Value,
            command.Name,
            command.Description,
            CommercialAddOnCatalog.QuotaCategory,
            command.AllowMultipleInstances,
            [BillingCycle.Monthly, BillingCycle.Yearly],
            command.ActorUserId,
            nowUtc,
            Trimmed(command.MutexGroup)
        );
        if (created.IsFailure)
            return created;

        var definition = created.Value;
        var filled = Fill(definition, command, grant.Value, nowUtc);
        if (filled.IsFailure)
            return Result.Failure<AddOnDefinition>(filled.Error);

        var settings = new AddOnDraftSettings(
            command.AllowMultipleInstances,
            command.MaxQuantityPerPurchase,
            Trimmed(command.MutexGroup),
            prerequisites.Value.IsEmpty ? AddOnPrerequisites.SeedFor([grant.Value.Key]) : prerequisites.Value,
            Trimmed(command.DisplayCategory),
            command.SortOrder
        );
        var configured = definition.ConfigureDraft(settings, command.ActorUserId, nowUtc);
        return configured.IsFailure ? Result.Failure<AddOnDefinition>(configured.Error) : Result.Success(definition);
    }

    private static Result Fill(
        AddOnDefinition definition,
        CreateQuotaAddOnCommand command,
        AddOnGrantSeed grant,
        DateTime nowUtc
    )
    {
        var key = EntitlementKey.Create(grant.Key);
        if (key.IsFailure)
            return key;
        var entitlement = AddOnEntitlementDefinition.Create(
            definition.Id,
            key.Value,
            grant.ValueType,
            grant.Amount,
            grant.MergeStrategy
        );
        if (entitlement.IsFailure)
            return entitlement;
        definition.AddEntitlementDefinition(entitlement.Value);

        var tiers = AddOnPriceTierFactory.Create(definition.Id, command.MonthlyUsd, command.YearlyUsd);
        if (tiers.IsFailure)
            return tiers;
        foreach (var tier in tiers.Value)
            definition.AddPriceTier(tier);

        // Textos en/es opcionales al crear; también se fijan después con PUT labels.
        if (string.IsNullOrWhiteSpace(command.EsName) && string.IsNullOrWhiteSpace(command.EsDescription))
            return Result.Success();
        var labels = LocalizedLabel.Create(command.Name, command.Description, command.EsName, command.EsDescription);
        if (labels.IsFailure)
            return labels;
        definition.SetLabels(labels.Value, command.ActorUserId, nowUtc);
        return Result.Success();
    }

    private static string? Trimmed(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
