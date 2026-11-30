using BuildingBlocks.Results;
using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Application.Common;
using TaxVision.Subscription.Application.Usage;
using TaxVision.Subscription.Domain.Seats;
using TaxVision.Subscription.Domain.Subscriptions;

namespace TaxVision.Subscription.Application.Subscriptions;

/// <summary>
/// Si la oficina cabe en el plan destino: asientos ocupados (Auth) y capacidades ya usadas (p. ej. buzones). Una sola
/// fuente para la vista previa y para la ejecución del cambio de plan, que así nunca dicen cosas distintas.
/// </summary>
public sealed class PlanChangeFitCheck(
    IPlanRepository plans,
    IModuleRepository modules,
    ITenantUsageSummaryRepository usage,
    ITenantUserCountClient userCounts
)
{
    public async Task<PlanChangeFit> MeasureAsync(
        TenantSubscription subscription,
        PlanChangeResolution change,
        IReadOnlyList<SubscriptionSeat> seats,
        CancellationToken ct
    )
    {
        var capacity = await DowngradeFit.MeasureAsync(
            subscription.TenantId,
            change.PlanVersion,
            seats,
            userCounts,
            ct
        );
        return new PlanChangeFit(
            change.Direction == PlanChangeDirection.Downgrade,
            capacity,
            await ConsequencesAsync(subscription, change, ct)
        );
    }

    // Edición contratada frente a la del plan destino, con el consumo medido de la oficina.
    private async Task<IReadOnlyList<PlanChangeConsequence>?> ConsequencesAsync(
        TenantSubscription subscription,
        PlanChangeResolution change,
        CancellationToken ct
    )
    {
        var current = PlanPricing.FindVersion(
            await plans.GetByIdAsync(subscription.PlanId, ct),
            subscription.PlanVersionId
        );
        var catalog = await modules.GetAllAsync(ct);
        if (current is null || catalog.Count == 0)
            return null;

        var from = EditionValues.Of(current, catalog);
        var to = EditionValues.Of(change.PlanVersion, catalog);
        if (from.IsFailure || to.IsFailure)
            return null;
        return PlanChangeConsequences.Compute(
            from.Value,
            to.Value,
            await usage.GetLatestPerKeyAsync(subscription.TenantId, ct)
        );
    }
}
