using BuildingBlocks.Common;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Application.Catalog.Audit;
using Wolverine;

namespace TaxVision.Subscription.Application.AddOns.Commands.PublishAddOn;

/// <summary>Publica un add-on en borrador: desde ese momento se ofrece y se vende. Abre su primera edición de precio.</summary>
public static class PublishAddOnHandler
{
    public static Task<Result> Handle(
        PublishAddOnCommand command,
        IAddOnDefinitionRepository addOnDefinitions,
        IUnitOfWork unitOfWork,
        ICatalogAuditLog audit,
        ICorrelationContext correlation,
        IMessageBus bus,
        CancellationToken ct
    ) =>
        AddOnSaleChange.ApplyAsync(
            new AddOnSaleChange.Request(
                command.AddOnDefinitionId,
                command.Reason,
                command.ActorUserId,
                "addon.published",
                (definition, nowUtc) => definition.Publish(command.ActorUserId, nowUtc)
            ),
            addOnDefinitions,
            unitOfWork,
            audit,
            correlation.CorrelationId,
            bus,
            ct
        );
}
