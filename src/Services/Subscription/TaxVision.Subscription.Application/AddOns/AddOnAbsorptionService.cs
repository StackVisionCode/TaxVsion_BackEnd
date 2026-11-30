using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using Microsoft.Extensions.Logging;
using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Application.Common;
using TaxVision.Subscription.Domain.AddOns;
using TaxVision.Subscription.Domain.Plans;
using Wolverine;

namespace TaxVision.Subscription.Application.AddOns;

/// <summary>
/// Absorción de add-ons en un cambio de plan: cancela los add-ons de tipo módulo que el plan destino
/// ya cubre y (F8) los de feature cuya clave la edición destino ya trae en True, para no cobrar dos veces lo mismo. No hace SaveChanges — lo hace el llamador,
/// junto con el recálculo de entitlements que ya dispara tras el cambio de plan.
/// </summary>
public static class AddOnAbsorptionService
{
    private const string AbsorbedReason = "Absorbed by plan upgrade";

    public static async Task AbsorbCoveredByPlanAsync(
        Guid tenantId,
        SubscriptionPlanVersion planVersion,
        ITenantAddOnRepository tenantAddOns,
        IAddOnDefinitionRepository addOnDefinitions,
        IMessageBus bus,
        ISubscriptionMetrics metrics,
        string correlationId,
        Guid actorUserId,
        DateTime nowUtc,
        ILogger logger,
        CancellationToken ct
    )
    {
        var planModules = new HashSet<string>(StringComparer.Ordinal);
        foreach (var feature in planVersion.Features)
        {
            if (feature.DefaultEnabled && feature.FeatureKey.Value.StartsWith("module.", StringComparison.Ordinal))
                planModules.Add(feature.FeatureKey.Value);
        }
        var targetValues = EditionValues.WithoutModuleCatalog(planVersion);

        var addOns = await tenantAddOns.GetByTenantIdForUpdateAsync(tenantId, ct);
        var absorbedCount = 0;
        var absorbedAmount = 0m;
        string? currency = null;

        foreach (var addOn in addOns)
        {
            var definition = await addOnDefinitions.GetByIdAsync(addOn.AddOnDefinitionId, ct);
            if (definition is null || !IsAbsorbed(definition, planModules, targetValues))
                continue;

            var superseded = addOn.SupersedeByPlan(AbsorbedReason, actorUserId, nowUtc);
            if (superseded.IsFailure)
                continue;

            await bus.PublishAsync(
                new AddOnCancelledIntegrationEvent
                {
                    TenantId = tenantId,
                    CorrelationId = correlationId,
                    TenantAddOnId = addOn.Id,
                    AddOnCode = addOn.AddOnCode,
                    Reason = AbsorbedReason,
                }
            );
            metrics.RecordAddOnAbsorbed(addOn.AddOnCode);
            absorbedCount++;
            absorbedAmount += addOn.UnitPrice.Amount * addOn.Quantity;
            currency ??= addOn.UnitPrice.Currency;
        }

        if (absorbedCount > 0)
            logger.LogInformation(
                "Absorbed {Count} add-on(s) for tenant {TenantId} on plan change; saving {Amount} {Currency} per period.",
                absorbedCount,
                tenantId,
                absorbedAmount,
                currency
            );
    }

    // Módulos que el plan ya cubre, o (F8) solo features que la edición destino ya trae en True.
    private static bool IsAbsorbed(
        AddOnDefinition definition,
        IReadOnlyCollection<string> planModules,
        IReadOnlyDictionary<string, string> targetValues
    ) =>
        definition.IsAbsorbedByPlanModules(planModules)
        || (definition.GrantsOnlyFeatures && definition.IsCoveredBy(targetValues));
}
