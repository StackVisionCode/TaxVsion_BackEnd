using BuildingBlocks.Common;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Application.Catalog.Audit;
using TaxVision.Subscription.Application.Quotas;
using TaxVision.Subscription.Domain.AddOns;
using TaxVision.Subscription.Domain.Quotas;
using Wolverine;

namespace TaxVision.Subscription.Application.AddOns.Commands.PublishAddOn;

/// <summary>
/// Publica un add-on en borrador: desde ese momento se ofrece y se vende. Abre su primera edición de precio. D4: un
/// add-on de un cupo que su servicio no hace cumplir (Measure, Off o sin aviso) no se publica.
/// </summary>
public static class PublishAddOnHandler
{
    public static async Task<Result> Handle(
        PublishAddOnCommand command,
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
                "addon.published",
                (definition, nowUtc) => Publish(definition, modes, command.ActorUserId, nowUtc),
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

    private static Result Publish(
        AddOnDefinition definition,
        IReadOnlyDictionary<string, QuotaEnforcementState> modes,
        Guid actorUserId,
        DateTime nowUtc
    )
    {
        var enforced = QuotaAddOnPublicationPolicy.EnsureEnforced(definition, modes);
        return enforced.IsFailure ? enforced : definition.Publish(actorUserId, nowUtc);
    }
}
