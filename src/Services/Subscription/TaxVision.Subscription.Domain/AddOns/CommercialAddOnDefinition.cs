using BuildingBlocks.Results;
using TaxVision.Subscription.Domain.Catalog;
using TaxVision.Subscription.Domain.ValueObjects;

namespace TaxVision.Subscription.Domain.AddOns;

/// <summary>Un add-on comercial de la matriz aprobada (COM-014), listo para crearse en borrador.</summary>
public sealed record CommercialAddOnDefinition(
    Guid Id,
    string Code,
    string Category,
    string EnName,
    string EnDescription,
    string EsName,
    string EsDescription,
    bool AllowMultipleInstances,
    string? MutexGroup,
    decimal MonthlyUsd,
    decimal YearlyUsd,
    IReadOnlyList<AddOnGrantSeed> Grants,
    AddOnPrerequisiteSet? Prerequisites = null
)
{
    /// <summary>Los requisitos explícitos o, si no hay, la semilla según lo que concede.</summary>
    public AddOnPrerequisiteSet EffectivePrerequisites =>
        Prerequisites ?? AddOnPrerequisites.SeedFor(Grants.Select(grant => grant.Key));

    /// <summary>
    /// El add-on en borrador, con sus claves, precios y textos en/es. Nadie lo puede comprar hasta que se publique. El
    /// nombre en inglés es el comercial que lleva el recibo.
    /// </summary>
    public Result<AddOnDefinition> BuildDraft(DateTime nowUtc)
    {
        var code = AddOnCode.Create(Code);
        if (code.IsFailure)
            return Result.Failure<AddOnDefinition>(code.Error);
        var created = AddOnDefinition.Seed(
            Id,
            code.Value,
            EnName,
            EnDescription,
            Category,
            AllowMultipleInstances,
            [BillingCycle.Monthly, BillingCycle.Yearly],
            nowUtc,
            MutexGroup
        );
        if (created.IsFailure)
            return created;

        var definition = created.Value;
        var filled = Fill(definition);
        return filled.IsFailure ? Result.Failure<AddOnDefinition>(filled.Error) : Result.Success(definition);
    }

    private Result Fill(AddOnDefinition definition)
    {
        foreach (var grant in Grants)
        {
            var key = EntitlementKey.Create(grant.Key);
            if (key.IsFailure)
                return key;
            var entitlement = AddOnEntitlementDefinition.Create(
                definition.Id,
                key.Value,
                grant.ValueType,
                grant.Amount,
                grant.MergeStrategy
            );
            if (entitlement.IsFailure)
                return entitlement;
            definition.AddEntitlementDefinition(entitlement.Value);
        }

        foreach (var (cycle, amount) in new[] { (BillingCycle.Monthly, MonthlyUsd), (BillingCycle.Yearly, YearlyUsd) })
        {
            var price = Money.Create(amount, "USD");
            if (price.IsFailure)
                return price;
            var tier = AddOnPriceTier.Create(definition.Id, cycle, 1, null, price.Value);
            if (tier.IsFailure)
                return tier;
            definition.AddPriceTier(tier.Value);
        }

        var labels = LocalizedLabel.Create(EnName, EnDescription, EsName, EsDescription);
        if (labels.IsFailure)
            return labels;
        definition.SetLabels(labels.Value, Guid.Empty, definition.CreatedAtUtc);
        definition.SeedPrerequisites(EffectivePrerequisites, Guid.Empty, definition.CreatedAtUtc);
        return Result.Success();
    }
}
