using TaxVision.Subscription.Application.Catalog.PriceChanges;
using TaxVision.Subscription.Domain.Pricing;
using TaxVision.Subscription.Domain.ValueObjects;

namespace TaxVision.Subscription.Application.Catalog.PriceMigrations;

/// <summary>
/// Lo que cambia para una oficina: sus ítems que todavía pagan otra edición, lo que suman hoy y con la edición destino,
/// desde qué renovación (la primera de cada ítem tras el aviso; la oficina toma la más próxima) y qué lo impide. La usan
/// la vista previa y el job, para que agenden lo mismo que se mostró.
/// </summary>
public static class PriceMigrationOffices
{
    public const string AlreadyScheduled = "PriceChange.AlreadyScheduled";
    public const string CycleNotAvailable = "PriceChange.CycleNotAvailable";

    public static IReadOnlyList<PriceMigrationOfficePreview> Preview(
        IEnumerable<IPricedHolding> holdings,
        IPriceEdition target,
        DateTime notBeforeUtc
    ) =>
        ToMove(holdings, target)
            .GroupBy(holding => holding.TenantId)
            .OrderBy(group => group.Key)
            .Select(group => Quote(group.Key, [.. group], target, notBeforeUtc, migrationId: null))
            .ToList();

    /// <summary>Los ítems vivos que todavía no pagan la edición destino.</summary>
    public static IReadOnlyList<IPricedHolding> ToMove(IEnumerable<IPricedHolding> holdings, IPriceEdition target) =>
        [.. holdings.Where(holding => holding.IsLive && holding.ContractedPrice.EditionId != target.Id)];

    public static PriceMigrationOfficePreview Quote(
        Guid tenantId,
        IReadOnlyList<IPricedHolding> items,
        IPriceEdition target,
        DateTime notBeforeUtc,
        Guid? migrationId
    )
    {
        var effective = items
            .Select(item => PriceChangeSchedule.FirstRenewalOnOrAfter(item, notBeforeUtc))
            .Where(date => date is not null)
            .Min();
        return new PriceMigrationOfficePreview(
            tenantId,
            items.Sum(item => item.Units),
            items[0].BillingCycle.ToString(),
            items.Sum(item => PriceImpactGrouping.Cents(item.UnitPrice) * item.Units),
            items.Sum(item => PriceImpactGrouping.Cents(NewUnitPrice(item, target) ?? item.UnitPrice) * item.Units),
            effective,
            BlockReason(items, target, migrationId)
        );
    }

    public static Money? NewUnitPrice(IPricedHolding item, IPriceEdition target) =>
        target.ContractedPriceFor(item.Units).For(item.BillingCycle);

    private static string? BlockReason(IReadOnlyList<IPricedHolding> items, IPriceEdition target, Guid? migrationId)
    {
        if (items.Any(item => item.ScheduledPriceMigrationId is { } other && other != migrationId))
            return AlreadyScheduled;
        return items.Any(item => NewUnitPrice(item, target) is null) ? CycleNotAvailable : null;
    }
}
