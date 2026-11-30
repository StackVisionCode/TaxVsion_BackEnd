using BuildingBlocks.Entitlements;
using BuildingBlocks.Results;
using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Application.Catalog.Labels;
using TaxVision.Subscription.Application.Common;
using TaxVision.Subscription.Domain.Catalog;
using TaxVision.Subscription.Domain.Entitlements;
using TaxVision.Subscription.Domain.Plans;

namespace TaxVision.Subscription.Application.Plans.Queries;

public static class GetPlansHandler
{
    public static async Task<Result<IReadOnlyList<PlanResponse>>> Handle(
        GetPlansQuery query,
        IPlanRepository plans,
        IModuleRepository modules,
        CancellationToken ct
    )
    {
        var onSale = await plans.GetOnSaleAsync(ct);
        var catalog = await modules.GetAllAsync(ct);

        var response = new List<PlanResponse>(onSale.Count);
        foreach (var plan in onSale)
        {
            var mapped = MapToResponse(plan, catalog);
            if (mapped is not null)
                response.Add(mapped);
        }

        return Result.Success<IReadOnlyList<PlanResponse>>(response);
    }

    private static PlanResponse? MapToResponse(SubscriptionPlan plan, IReadOnlyCollection<Module> catalog)
    {
        var version = plan.GetPublishedVersion();
        if (version is null)
            return null;

        return new PlanResponse(
            plan.Id,
            plan.Code.Value,
            plan.Name,
            plan.Description,
            plan.Tier.ToString(),
            PlanVersionEntitlements.GetMonthlyPriceUsd(version),
            version.SupportedBillingCycles.Select(cycle => cycle.ToString()).ToArray(),
            PlanVersionEntitlements.GetPricesUsdByCycle(version),
            PlanVersionEntitlements.GetInt(version, "seats.max", fallback: 0),
            PlanVersionEntitlements.GetInt(version, "invitations.max_pending", fallback: 0),
            PlanVersionEntitlements.GetLong(version, "storage.max_bytes", fallback: 0),
            PlanVersionEntitlements.GetEnabledModules(version),
            plan.SalesRank.Value,
            plan.IsFeatured,
            CatalogLabels.Of(plan.Labels, plan.Name, plan.Description),
            Modules(version, catalog),
            Capabilities(version, catalog)
        );
    }

    // F10: módulos encendidos por el plan (con los base), con su nombre en/es.
    private static IReadOnlyList<PlanModuleResponse>? Modules(
        SubscriptionPlanVersion version,
        IReadOnlyCollection<Module> catalog
    )
    {
        var enabled = ContractedEntitlementPolicy.EnabledModules(version, catalog);
        if (enabled.IsFailure)
            return null;
        return catalog
            .Where(module => enabled.Value.Contains(module.Code, StringComparer.OrdinalIgnoreCase))
            .Select(module => new PlanModuleResponse(module.Code, CatalogLabels.Of(module)))
            .ToArray();
    }

    // F10: cada clave del registro con el valor que da el plan (edición + plataforma), sin máximos técnicos.
    private static IReadOnlyList<PlanCapabilityResponse>? Capabilities(
        SubscriptionPlanVersion version,
        IReadOnlyCollection<Module> catalog
    )
    {
        var values = EditionValues.Of(version, catalog);
        if (values.IsFailure)
            return null;
        return EntitlementKeyRegistry
            .All.Where(descriptor => values.Value.ContainsKey(descriptor.Key))
            .Select(descriptor => new PlanCapabilityResponse(
                descriptor.Key,
                descriptor.Kind.ToString(),
                descriptor.Unit,
                descriptor.Period.ToString(),
                ValueOf(values.Value[descriptor.Key]),
                descriptor.Labels
            ))
            .ToArray();
    }

    private static CapabilityValueResponse ValueOf(string raw)
    {
        var parsed = EntitlementValue.Parse(raw);
        return parsed.IsFailure
            ? new CapabilityValueResponse("Text", Text: raw)
            : new CapabilityValueResponse(parsed.Value.State.ToString(), parsed.Value.Limit);
    }
}
