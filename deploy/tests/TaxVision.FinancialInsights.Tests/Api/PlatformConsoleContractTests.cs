using TaxVision.FinancialInsights.Api.Controllers;
using TaxVision.Testing.PlatformAuthorization;

namespace TaxVision.FinancialInsights.Tests.Api;

/// <summary>Contrato con la consola de plataforma: los endpoints de FinancialInsights que usa existen y traen lo que lee.</summary>
public sealed class PlatformConsoleContractTests
{
    [PlatformConsoleContractFact]
    public void Console_contract_matches_the_financialInsights_endpoints() =>
        PlatformConsoleContract.Verify("FinancialInsights", typeof(FinancialAdminController).Assembly);
}
