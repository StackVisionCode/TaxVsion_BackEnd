using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Application.Catalog;
using TaxVision.Subscription.Application.Catalog.Audit;
using TaxVision.Subscription.Application.Platform;
using TaxVision.Subscription.Domain.AddOns;
using TaxVision.Subscription.Domain.Catalog;
using Wolverine;

namespace TaxVision.Subscription.Application.AddOns.Commands;

/// <summary>
/// Publicar, retirar o devolver a la venta un add-on: motivo obligatorio, la transición del agregado, auditoría de catálogo, guardar y después
/// avisar con <see cref="CatalogChangedIntegrationEvent"/>. Los add-ons de módulo los gobierna el catálogo de módulos.
/// </summary>
public static class AddOnSaleChange
{
    public sealed record Request(
        Guid AddOnDefinitionId,
        string? Reason,
        Guid ActorUserId,
        string Action,
        Func<AddOnDefinition, DateTime, Result> Transition,
        PlatformOperatorStamp? Operator = null
    );

    public static async Task<Result> ApplyAsync(
        Request request,
        IAddOnDefinitionRepository addOnDefinitions,
        IUnitOfWork unitOfWork,
        ICatalogAuditLog audit,
        string correlationId,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var reason = CatalogReason.Validate(request.Reason);
        if (reason.IsFailure)
            return reason;
        var definition = await addOnDefinitions.GetByIdForUpdateAsync(request.AddOnDefinitionId, ct);
        var editable = EnsureEditable(definition);
        if (editable.IsFailure)
            return editable;

        var before = CatalogAuditViews.Of(definition!);
        var nowUtc = DateTime.UtcNow;
        var changed = request.Transition(definition!, nowUtc);
        if (changed.IsFailure)
            return changed;

        var operatorAudit = SubscriptionOperatorAudit.ForCatalog(
            request.Operator,
            request.Action,
            CatalogAuditViews.Target(definition!),
            request.Reason!.Trim()
        );
        if (operatorAudit.IsFailure)
            return operatorAudit;

        await RecordAsync(audit, request, definition!, before, correlationId, nowUtc, ct);
        await unitOfWork.SaveChangesAsync(ct);
        await bus.PublishAsync(
            new CatalogChangedIntegrationEvent
            {
                ChangeKind = request.Action,
                EntityId = definition!.Id,
                EntityCode = definition.Code.Value,
                CorrelationId = correlationId,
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
            ? Result.Failure(new Error("Module.ManagedByCatalog", "Module add-ons are managed by the module catalog."))
            : Result.Success();
    }

    private static Task RecordAsync(
        ICatalogAuditLog audit,
        Request request,
        AddOnDefinition definition,
        object before,
        string correlationId,
        DateTime nowUtc,
        CancellationToken ct
    ) =>
        CatalogAudit.RecordAsync(
            audit,
            CatalogAuditActor.ForUser(request.ActorUserId),
            request.Action,
            CatalogAuditViews.Target(definition),
            before,
            CatalogAuditViews.Of(definition),
            request.Reason!.Trim(),
            correlationId,
            nowUtc,
            ct
        );
}
