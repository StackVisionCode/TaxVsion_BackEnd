using TaxVision.Growth.Api.Controllers;
using TaxVision.Testing.PlatformAuthorization;

namespace TaxVision.Growth.Tests.Api;

/// <summary>Contrato con la consola de plataforma: los endpoints de Growth que usa existen y traen lo que lee.</summary>
public sealed class PlatformConsoleContractTests
{
    [PlatformConsoleContractFact]
    public void Console_contract_matches_the_growth_endpoints() =>
        PlatformConsoleContract.Verify("Growth", typeof(CodesController).Assembly);
}
