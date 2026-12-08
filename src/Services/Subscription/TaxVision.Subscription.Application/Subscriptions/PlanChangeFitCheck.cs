using BuildingBlocks.Results;
using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Application.Common;
using TaxVision.Subscription.Application.Usage;
using TaxVision.Subscription.Domain.Plans;
using TaxVision.Subscription.Domain.Seats;
using TaxVision.Subscription.Domain.Subscriptions;

namespace TaxVision.Subscription.Application.Subscriptions;

/// <summary>
/// Si la oficina cabe en el plan destino: asientos ocupados (Auth), archivos (CloudStorage) y capacidades ya usadas
/// (p. ej. buzones). Una sola fuente para la vista previa y para la ejecución del cambio de plan, que así nunca dicen cosas distintas.
/// </summary>
public sealed class PlanChangeFitCheck(
    IPlanRepository plans,
    IModuleRepository modules,
    ITenantUsageSummaryRepository usage,
    ITenantUserCountClient userCounts,
    ISubscriberMigrationReads offices,
    IStorageUsageClient storageUsage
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
        var current = PlanPricing.FindVersion(
            await plans.GetByIdAsync(subscription.PlanId, ct),
            subscription.PlanVersionId
        );
        var isDowngrade = change.Direction == PlanChangeDirection.Downgrade;
        var storage =
            isDowngrade && current is not null
                ? await DowngradeStorage.MeasureAsync(
                    subscription.TenantId,
                    current,
                    change.PlanVersion,
                    offices,
                    storageUsage,
                    ct
                )
                : null;
        var consequences = await ConsequencesAsync(subscription, current, change, ct);
        if (storage is not null)
            // El espacio total de la oficina, no solo el de la edición.
            consequences = consequences
                ?.Select(item => item.Key == CommercialTerms.StorageMaxBytesKey ? storage.AsConsequence() : item)
                .ToList();
        return new PlanChangeFit(isDowngrade, capacity, consequences, storage);
    }

    // Edición contratada frente a la del plan destino, con el consumo medido de la oficina.
    private async Task<IReadOnlyList<PlanChangeConsequence>?> ConsequencesAsync(
        TenantSubscription subscription,
        SubscriptionPlanVersion? current,
        PlanChangeResolution change,
        CancellationToken ct
    )
    {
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
