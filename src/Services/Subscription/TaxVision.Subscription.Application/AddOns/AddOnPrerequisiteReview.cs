using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using Microsoft.Extensions.Logging;
using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Application.Common;
using TaxVision.Subscription.Domain.AddOns;
using TaxVision.Subscription.Domain.Plans;
using Wolverine;

namespace TaxVision.Subscription.Application.AddOns;

/// <summary>
/// D-61 (PW-26): tras un cambio de plan, el add-on cuyo requisito la edición nueva ya no da se cancela (sirve hasta el
/// fin de su período y no se renueva) y se avisa al owner. Usa la misma cuenta que la compra (edición con módulos,
/// excepciones y add-ons activos). No hace SaveChanges: lo hace el llamador.
/// </summary>
public static class AddOnPrerequisiteReview
{
    public const string Reason = "Plan no longer includes what this add-on extends";

    public static async Task CancelUnsupportedAsync(
        Guid tenantId,
        SubscriptionPlanVersion planVersion,
        ITenantAddOnRepository tenantAddOns,
        IAddOnDefinitionRepository addOnDefinitions,
        IModuleRepository modules,
        ITenantEntitlementOverrideRepository overrides,
        IMessageBus bus,
        string correlationId,
        Guid actorUserId,
        DateTime nowUtc,
        ILogger logger,
        CancellationToken ct
    )
    {
        var edition = EditionValues.Of(planVersion, await modules.GetAllAsync(ct));
        if (edition.IsFailure)
        {
            // Sin la cuenta completa no se cancela nada: mejor cobrar un período más que cortar algo pagado.
            logger.LogWarning(
                "Add-on prerequisites of tenant {TenantId} not reviewed: {Code}.",
                tenantId,
                edition.Error.Code
            );
            return;
        }

        var owned = await tenantAddOns.GetByTenantIdForUpdateAsync(tenantId, ct);
        var values = await TenantEligibilityValues.OfAsync(
            edition.Value,
            tenantId,
            owned,
            overrides,
            addOnDefinitions,
            nowUtc,
            ct
        );

        foreach (var addOn in owned)
        {
            var definition = await addOnDefinitions.GetByIdAsync(addOn.AddOnDefinitionId, ct);
            if (definition is null || AddOnEligibilityRules.MissingPrerequisite(definition, values) is not { } missing)
                continue;
            if (addOn.CancelActive(Reason, actorUserId, nowUtc).IsFailure)
                continue;

            await bus.PublishAsync(
                new AddOnCancelledIntegrationEvent
                {
                    TenantId = tenantId,
                    CorrelationId = correlationId,
                    TenantAddOnId = addOn.Id,
                    AddOnCode = addOn.AddOnCode,
                    Reason = Reason,
                }
            );
            await bus.PublishAsync(
                new AddOnPrerequisiteLostIntegrationEvent
                {
                    TenantId = tenantId,
                    CorrelationId = correlationId,
                    TenantAddOnId = addOn.Id,
                    AddOnCode = addOn.AddOnCode,
                    AddOnName = definition.Name,
                    MissingKey = missing,
                    AccessUntilUtc = addOn.CurrentPeriodEndUtc,
                }
            );
            logger.LogInformation(
                "Add-on {AddOnCode} of tenant {TenantId} cancelled at period end: the plan no longer gives {Key}.",
                addOn.AddOnCode,
                tenantId,
                missing
            );
        }
    }
}
