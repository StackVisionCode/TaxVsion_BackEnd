using BuildingBlocks.Common;
using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Application.Catalog.Audit;
using TaxVision.Subscription.Application.Catalog.PriceChanges;
using TaxVision.Subscription.Application.Platform;
using TaxVision.Subscription.Domain.AddOns;
using TaxVision.Subscription.Domain.Catalog;
using TaxVision.Subscription.Domain.ValueObjects;
using Wolverine;

namespace TaxVision.Subscription.Application.AddOns.Commands.SetAddOnPrices;

public static class SetAddOnPricesHandler
{
    // PRC-01: edición nueva (tramos clonados), idempotente ante el mismo precio y auditada con motivo. Guarda y después
    // avisa al catálogo.
    public static async Task<Result> Handle(
        SetAddOnPricesCommand command,
        IAddOnDefinitionRepository addOnDefinitions,
        IUnitOfWork unitOfWork,
        ICatalogAuditLog audit,
        ICorrelationContext correlation,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var reason = PriceChangeReason.Validate(command.Reason);
        if (reason.IsFailure)
            return reason;

        var definition = await addOnDefinitions.GetByIdForUpdateAsync(command.AddOnDefinitionId, ct);
        var editable = EnsureEditable(definition);
        if (editable.IsFailure)
            return editable;

        var before = CatalogAuditViews.Of(definition!);
        var revised = Revise(definition!, command);
        if (revised.IsFailure || !revised.Value)
            return revised;

        var operatorAudit = SubscriptionOperatorAudit.ForCatalog(
            command.Operator,
            "addon.prices",
            CatalogAuditViews.Target(definition!),
            command.Reason
        );
        if (operatorAudit.IsFailure)
            return operatorAudit;

        await RecordAsync(audit, command, definition!, before, correlation.CorrelationId, ct);
        await unitOfWork.SaveChangesAsync(ct);
        await bus.PublishAsync(
            new CatalogChangedIntegrationEvent
            {
                ChangeKind = "addon.prices",
                EntityId = definition!.Id,
                EntityCode = definition.Code.Value,
                CorrelationId = correlation.CorrelationId,
            }
        );
        await SubscriptionOperatorAudit.PublishAsync(bus, operatorAudit.Value);
        return Result.Success();
    }

    private static Result EnsureEditable(AddOnDefinition? definition)
    {
        if (definition is null)
            return Result.Failure(new Error("AddOn.NotFound", "Add-on does not exist."));

        return string.Equals(definition.Category, "module", StringComparison.OrdinalIgnoreCase)
            ? Result.Failure(
                new Error("Module.ManagedByCatalog", "Module add-on prices are managed by the module catalog.")
            )
            : Result.Success();
    }

    private static Result<bool> Revise(AddOnDefinition definition, SetAddOnPricesCommand command)
    {
        var monthly = Money.Create(command.MonthlyUsd, "USD");
        if (monthly.IsFailure)
            return Result.Failure<bool>(monthly.Error);
        var yearly = Money.Create(command.YearlyUsd, "USD");
        if (yearly.IsFailure)
            return Result.Failure<bool>(yearly.Error);

        return definition.RevisePrices(
            monthly.Value,
            yearly.Value,
            command.Reason,
            command.ActorUserId,
            DateTime.UtcNow
        );
    }

    private static Task RecordAsync(
        ICatalogAuditLog audit,
        SetAddOnPricesCommand command,
        AddOnDefinition definition,
        object before,
        string correlationId,
        CancellationToken ct
    ) =>
        CatalogAudit.RecordIfChangedAsync(
            audit,
            CatalogAuditActor.ForUser(command.ActorUserId),
            "addon.prices",
            CatalogAuditViews.Target(definition),
            before,
            CatalogAuditViews.Of(definition),
            command.Reason,
            correlationId,
            DateTime.UtcNow,
            ct
        );
}
