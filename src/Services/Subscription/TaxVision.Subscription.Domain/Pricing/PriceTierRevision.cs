using BuildingBlocks.Results;
using TaxVision.Subscription.Domain.ValueObjects;

namespace TaxVision.Subscription.Domain.Pricing;

/// <summary>
/// Tramos de la edición nueva a partir de los actuales (PRICE-GAP-04): se conserva la forma. El primer tramo de cada
/// ciclo toma el precio pedido (el anual para el anual, el mensual para los demás) y los otros conservan su proporción
/// con él. Un ciclo soportado sin tramos recibe uno solo, de 1 en adelante.
/// </summary>
public static class PriceTierRevision
{
    public static Result<IReadOnlyList<PriceTierTerms>> Revise(
        IReadOnlyList<PriceTierTerms> current,
        IReadOnlyCollection<BillingCycle> supportedCycles,
        Money monthly,
        Money yearly
    )
    {
        var revised = new List<PriceTierTerms>();
        foreach (var cycle in supportedCycles)
        {
            var target = cycle == BillingCycle.Yearly ? yearly : monthly;
            var baseTier = BaseTierOf(current, cycle);
            if (baseTier is null)
            {
                revised.Add(new PriceTierTerms(cycle, 1, null, target));
                continue;
            }

            foreach (var tier in current)
            {
                if (tier.Cycle != cycle)
                    continue;
                var scaled = Scaled(tier.UnitAmount.Amount, baseTier.UnitAmount.Amount, target.Amount);
                var amount = Money.Create(scaled, target.Currency);
                if (amount.IsFailure)
                    return Result.Failure<IReadOnlyList<PriceTierTerms>>(amount.Error);
                revised.Add(tier with { UnitAmount = amount.Value });
            }
        }

        return Result.Success<IReadOnlyList<PriceTierTerms>>(revised);
    }

    /// <summary>Mismos tramos con los mismos importes, sin importar el orden.</summary>
    public static bool SameTerms(IReadOnlyList<PriceTierTerms> left, IReadOnlyList<PriceTierTerms> right)
    {
        if (left.Count != right.Count)
            return false;

        foreach (var tier in left)
        {
            if (!Contains(right, tier))
                return false;
        }

        return true;
    }

    /// <summary>Precio unitario del tramo que cubre el ciclo y la cantidad; null si ninguno.</summary>
    public static Money? UnitPriceFor(IEnumerable<PriceTierTerms> tiers, BillingCycle cycle, int quantity)
    {
        foreach (var tier in tiers)
        {
            if (tier.Covers(cycle, quantity))
                return tier.UnitAmount;
        }

        return null;
    }

    private static bool Contains(IReadOnlyList<PriceTierTerms> tiers, PriceTierTerms wanted)
    {
        foreach (var tier in tiers)
        {
            if (tier == wanted)
                return true;
        }

        return false;
    }

    private static PriceTierTerms? BaseTierOf(IReadOnlyList<PriceTierTerms> tiers, BillingCycle cycle)
    {
        PriceTierTerms? first = null;
        foreach (var tier in tiers)
        {
            if (tier.Cycle == cycle && (first is null || tier.MinQuantity < first.MinQuantity))
                first = tier;
        }

        return first;
    }

    private static decimal Scaled(decimal amount, decimal baseAmount, decimal targetBase) =>
        amount == baseAmount || baseAmount == 0m
            ? targetBase
            : decimal.Round(amount * targetBase / baseAmount, 2, MidpointRounding.AwayFromZero);
}
