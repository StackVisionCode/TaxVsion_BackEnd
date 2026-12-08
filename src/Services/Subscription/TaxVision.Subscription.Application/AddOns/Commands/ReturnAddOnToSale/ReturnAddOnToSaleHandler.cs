using BuildingBlocks.Common;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Application.Catalog.Audit;
using TaxVision.Subscription.Application.Quotas;
using TaxVision.Subscription.Domain.AddOns;
using TaxVision.Subscription.Domain.Quotas;
using Wolverine;

namespace TaxVision.Subscription.Application.AddOns.Commands.ReturnAddOnToSale;

/// <summary>
/// Devuelve a la venta un add-on retirado (de <c>Deprecated</c> a <c>Published</c>). Misma regla que al publicar (D4): un
/// add-on de un cupo que su servicio no hace cumplir no se vende.
/// </summary>
public static class ReturnAddOnToSaleHandler
{
    public static async Task<Result> Handle(
        ReturnAddOnToSaleCommand command,
        IAddOnDefinitionRepository addOnDefinitions,
        IQuotaEnforcementModeRepository quotaModes,
        IUnitOfWork unitOfWork,
        ICatalogAuditLog audit,
        ICorrelationContext correlation,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var modes = await ListQuotaEnforcementModesHandler.ModesByKeyAsync(quotaModes, ct);
        return await AddOnSaleChange.ApplyAsync(
            new AddOnSaleChange.Request(
                command.AddOnDefinitionId,
                command.Reason,
                command.ActorUserId,
                "addon.returned_to_sale",
                (definition, nowUtc) => Return(definition, modes, command.ActorUserId, nowUtc),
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

    private static Result Return(
        AddOnDefinition definition,
        IReadOnlyDictionary<string, QuotaEnforcementState> modes,
        Guid actorUserId,
        DateTime nowUtc
    )
    {
        var enforced = QuotaAddOnPublicationPolicy.EnsureEnforced(definition, modes);
        return enforced.IsFailure ? enforced : definition.Restore(actorUserId, nowUtc);
    }
}
