using TaxVision.Subscription.Application.Common;
using TaxVision.Subscription.Domain.Plans;
using TaxVision.Subscription.Domain.Pricing;
using TaxVision.Subscription.Domain.Subscriptions;
using TaxVision.Subscription.Domain.ValueObjects;

namespace TaxVision.Subscription.Application.Catalog.PriceChanges;

/// <summary>Agrupa lo que pagan las oficinas por edición y ciclo, hoy y con los tramos nuevos.</summary>
public static class PriceImpactGrouping
{
    /// <summary>Add-ons o asientos: cada uno a su precio de hoy y al del tramo nuevo para su cantidad.</summary>
    public static IReadOnlyList<PriceImpactGroup> OfHoldings(
        IEnumerable<IPricedHolding> holdings,
        IReadOnlyList<PriceTierTerms> newTiers,
        Guid? currentEditionId,
        int currentVersion
    ) =>
        holdings
            .Where(holding => holding.IsLive)
            .GroupBy(holding => (holding.ContractedPrice.EditionId, holding.BillingCycle))
            .OrderBy(group => group.Key.BillingCycle)
            .Select(group => new PriceImpactGroup(
                group.Key.EditionId,
                group.Key.EditionId is { } id && id == currentEditionId ? currentVersion : null,
                group.Key.BillingCycle.ToString(),
                group.Select(holding => holding.TenantId).Distinct().Count(),
                group.Sum(holding => holding.Units),
                group.Sum(holding => Cents(holding.UnitPrice) * holding.Units),
                group.Sum(holding => NewCents(newTiers, holding.BillingCycle, holding.Units, holding.UnitPrice))
            ))
            .ToList();

    /// <summary>Planes: cada oficina a la edición que paga y al tramo nuevo de su ciclo.</summary>
    public static IReadOnlyList<PriceImpactGroup> OfSubscriptions(
        SubscriptionPlan plan,
        IEnumerable<TenantSubscription> subscriptions,
        IReadOnlyList<PriceTierTerms> newTiers
    ) =>
        subscriptions
            .Where(office => office.Status is not (SubscriptionStatus.Cancelled or SubscriptionStatus.Expired))
            .GroupBy(office => (office.PlanVersionId, office.BillingCycle))
            .OrderBy(group => group.Key.BillingCycle)
            .Select(group =>
            {
                var version = PlanPricing.FindVersion(plan, group.Key.PlanVersionId);
                var current = version is null
                    ? 0
                    : PlanPricing.ResolveBaseSubscriptionPrice(version, group.Key.BillingCycle)?.AmountCents ?? 0;
                var next = PriceTierRevision.UnitPriceFor(newTiers, group.Key.BillingCycle, 1);
                return new PriceImpactGroup(
                    group.Key.PlanVersionId,
                    version?.VersionNumber,
                    group.Key.BillingCycle.ToString(),
                    group.Count(),
                    group.Count(),
                    current * group.Count(),
                    (next is null ? current : Cents(next)) * group.Count()
                );
            })
            .ToList();

    public static long Cents(Money money) => (long)Math.Round(money.Amount * 100m, MidpointRounding.AwayFromZero);

    // Sin tramo nuevo para ese ciclo, el precio no cambia.
    private static long NewCents(IReadOnlyList<PriceTierTerms> tiers, BillingCycle cycle, int units, Money current) =>
        Cents(PriceTierRevision.UnitPriceFor(tiers, cycle, units) ?? current) * units;
}
