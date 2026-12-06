using TaxVision.Subscription.Api.Controllers;
using TaxVision.Testing.PlatformAuthorization;

namespace TaxVision.Subscription.Tests.Api;

/// <summary>Contrato con la consola de plataforma: los endpoints de Subscription que usa existen y traen lo que lee.</summary>
public sealed class PlatformConsoleContractTests
{
    [PlatformConsoleContractFact]
    public void Console_contract_matches_the_subscription_endpoints()
    {
        // Los recálculos por plan y de todos los planes anotan int, pero mandan un objeto anónimo con el conteo.
        var options = new PlatformConsoleContractOptions();
        options.Responses["POST /admin/subscription/plans/{id}/recalculate-entitlements"] = typeof(PlanRecalculation);
        options.Responses["POST /admin/subscription/recalculate-entitlements/all"] = typeof(AllPlansRecalculation);
        PlatformConsoleContract.Verify("Subscription", typeof(AddOnTierChangeController).Assembly, options);
    }

    private sealed record PlanRecalculation(int QueuedTenants);

    private sealed record AllPlansRecalculation(int QueuedPlans);
}
