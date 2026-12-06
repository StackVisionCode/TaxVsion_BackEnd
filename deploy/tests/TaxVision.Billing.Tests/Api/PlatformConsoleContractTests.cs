using TaxVision.Billing.Api.Controllers;
using TaxVision.Testing.PlatformAuthorization;

namespace TaxVision.Billing.Tests.Api;

/// <summary>Contrato con la consola de plataforma: los endpoints de Billing que usa existen y traen lo que lee.</summary>
public sealed class PlatformConsoleContractTests
{
    [PlatformConsoleContractFact]
    public void Console_contract_matches_the_billing_endpoints() =>
        PlatformConsoleContract.Verify("Billing", typeof(BillingAdminController).Assembly);
}
