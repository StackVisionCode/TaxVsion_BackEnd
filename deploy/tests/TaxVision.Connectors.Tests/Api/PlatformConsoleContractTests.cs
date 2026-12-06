using TaxVision.Connectors.Api.Controllers;
using TaxVision.Testing.PlatformAuthorization;

namespace TaxVision.Connectors.Tests.Api;

/// <summary>Contrato con la consola de plataforma: los endpoints de Connectors que usa existen y traen lo que lee.</summary>
public sealed class PlatformConsoleContractTests
{
    [PlatformConsoleContractFact]
    public void Console_contract_matches_the_connectors_endpoints() =>
        PlatformConsoleContract.Verify("Connectors", typeof(AccountsController).Assembly);
}
