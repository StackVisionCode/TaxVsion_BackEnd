using BuildingBlocks.Common;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Application.Catalog.Audit;
using Wolverine;

namespace TaxVision.Subscription.Application.AddOns.Commands.WithdrawAddOn;

/// <summary>
/// Retira un add-on de la venta (pasa a <c>Deprecated</c>): deja de ofrecerse y de comprarse. Lo ya comprado sigue y se
/// renueva como hasta ahora; no se cancela ni se corta nada.
/// </summary>
public static class WithdrawAddOnHandler
{
    public static Task<Result> Handle(
        WithdrawAddOnCommand command,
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
                "addon.withdrawn",
                (definition, nowUtc) => definition.Deprecate(command.ActorUserId, nowUtc),
                command.Operator
            ),
            addOnDefinitions,
            unitOfWork,
            audit,
            correlation.CorrelationId,
            bus,
            ct
        );
}
