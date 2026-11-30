using BuildingBlocks.Results;
using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Application.Common;
using TaxVision.Subscription.Domain.Pricing;
using TaxVision.Subscription.Domain.Seats;
using TaxVision.Subscription.Domain.ValueObjects;

namespace TaxVision.Subscription.Application.Catalog.PriceChanges;

/// <summary>
/// PRICE-GAP-12: antes de cambiar un precio, cuántas oficinas pagan cada edición y cuánto pagan hoy y pagarían con el
/// precio nuevo. Solo lee. El precio nuevo llega a las oficinas vigentes solo con una migración explícita.
/// </summary>
public static class PreviewPriceImpactHandler
{
    public static async Task<Result<PriceImpactPreview>> Handle(
        PreviewPriceImpactQuery query,
        IPlanRepository plans,
        IAddOnDefinitionRepository addOns,
        ISeatPricingRepository seatPricing,
        IPlanSubscriptionsAcrossTenants subscriptions,
        IPriceHoldingsAcrossTenants holdings,
        CancellationToken ct
    )
    {
        var monthly = Money.Create(query.MonthlyUsd, "USD");
        if (monthly.IsFailure)
            return Result.Failure<PriceImpactPreview>(monthly.Error);
        var yearly = Money.Create(query.YearlyUsd, "USD");
        if (yearly.IsFailure)
            return Result.Failure<PriceImpactPreview>(yearly.Error);

        return query.Kind switch
        {
            PriceConceptKind.Plan => await PlanAsync(query.Key, monthly.Value, yearly.Value, plans, subscriptions, ct),
            PriceConceptKind.AddOn => await AddOnAsync(query.Key, monthly.Value, yearly.Value, addOns, holdings, ct),
            _ => await SeatAsync(query.Key, monthly.Value, yearly.Value, seatPricing, holdings, ct),
        };
    }

    private static async Task<Result<PriceImpactPreview>> PlanAsync(
        string key,
        Money monthly,
        Money yearly,
        IPlanRepository plans,
        IPlanSubscriptionsAcrossTenants subscriptions,
        CancellationToken ct
    )
    {
        var plan = Guid.TryParse(key, out var planId) ? await plans.GetByIdAsync(planId, ct) : null;
        if (plan?.GetPublishedVersion() is not { } published)
            return Fail("Plan.NotFound", "Plan not found or without a published edition.");

        var tiers = plan.RevisedTiers(monthly, yearly);
        if (tiers.IsFailure)
            return Result.Failure<PriceImpactPreview>(tiers.Error);

        var groups = PriceImpactGrouping.OfSubscriptions(
            plan,
            await subscriptions.ListByPlanAcrossTenantsAsync(plan.Id, ct),
            tiers.Value
        );
        var same = SameAs(
            PlanPricing.ResolveBaseSubscriptionPrice(published, BillingCycle.Monthly)?.AmountCents,
            PlanPricing.ResolveBaseSubscriptionPrice(published, BillingCycle.Yearly)?.AmountCents,
            monthly,
            yearly
        );
        return Preview(
            PriceConceptKind.Plan,
            plan.Code.Value,
            plan.Name,
            published.VersionNumber,
            same,
            groups,
            monthly
        );
    }

    private static async Task<Result<PriceImpactPreview>> AddOnAsync(
        string key,
        Money monthly,
        Money yearly,
        IAddOnDefinitionRepository addOns,
        IPriceHoldingsAcrossTenants holdings,
        CancellationToken ct
    )
    {
        var definition = Guid.TryParse(key, out var id) ? await addOns.GetByIdAsync(id, ct) : null;
        if (definition is null)
            return Fail("AddOn.NotFound", "Add-on does not exist.");

        var tiers = definition.RevisedTiers(monthly, yearly);
        if (tiers.IsFailure)
            return Result.Failure<PriceImpactPreview>(tiers.Error);

        var groups = PriceImpactGrouping.OfHoldings(
            await holdings.ListLiveAddOnsAsync(definition.Id, ct),
            tiers.Value,
            definition.CurrentPriceEditionId,
            definition.PriceVersion
        );
        var same = SameAs(definition.ContractedPriceFor(1), monthly, yearly);
        return Preview(
            PriceConceptKind.AddOn,
            definition.Code.Value,
            definition.Name,
            definition.PriceVersion,
            same,
            groups,
            monthly
        );
    }

    private static async Task<Result<PriceImpactPreview>> SeatAsync(
        string key,
        Money monthly,
        Money yearly,
        ISeatPricingRepository seatPricing,
        IPriceHoldingsAcrossTenants holdings,
        CancellationToken ct
    )
    {
        if (!Enum.TryParse<SeatType>(key, ignoreCase: true, out var seatType))
            return Fail("Seat.InvalidType", "Unknown seat type.");
        var pricing = await seatPricing.GetAsync(ct);
        if (pricing is null)
            return Fail("SeatPricing.NotFound", "Seat pricing catalog does not exist.");

        var version = pricing.EditionVersionFor(seatType);
        var groups = PriceImpactGrouping.OfHoldings(
            await holdings.ListLiveSeatsAsync(seatType, ct),
            [new(BillingCycle.Monthly, 1, null, monthly), new(BillingCycle.Yearly, 1, null, yearly)],
            pricing.ContractedPriceFor(seatType).EditionId,
            version
        );
        var same = SameAs(pricing.ContractedPriceFor(seatType), monthly, yearly);
        return Preview(
            PriceConceptKind.Seat,
            seatType.ToString(),
            SeatTypeNames.Of(seatType),
            version,
            same,
            groups,
            monthly
        );
    }

    private static Result<PriceImpactPreview> Preview(
        PriceConceptKind kind,
        string code,
        string name,
        int currentVersion,
        bool samePrice,
        IReadOnlyList<PriceImpactGroup> groups,
        Money monthly
    )
    {
        var current = groups.Sum(group => group.CurrentAmountCents);
        var next = groups.Sum(group => group.NewAmountCents);
        var offices = groups.Sum(group => group.Offices);
        return Result.Success(
            new PriceImpactPreview(
                kind.ToString(),
                code,
                name,
                currentVersion,
                samePrice,
                groups,
                offices,
                current,
                next,
                monthly.Currency
            )
        );
    }

    private static bool SameAs(ContractedPrice current, Money monthly, Money yearly) =>
        SameAs(
            current.Monthly is null ? null : PriceImpactGrouping.Cents(current.Monthly),
            current.Yearly is null ? null : PriceImpactGrouping.Cents(current.Yearly),
            monthly,
            yearly
        );

    // Un ciclo sin precio hoy no se compara: el pedido no lo crea.
    private static bool SameAs(long? currentMonthly, long? currentYearly, Money monthly, Money yearly) =>
        (currentMonthly is null || currentMonthly == PriceImpactGrouping.Cents(monthly))
        && (currentYearly is null || currentYearly == PriceImpactGrouping.Cents(yearly));

    private static Result<PriceImpactPreview> Fail(string code, string message) =>
        Result.Failure<PriceImpactPreview>(new Error(code, message));
}
