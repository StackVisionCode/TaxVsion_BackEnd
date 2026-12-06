using TaxVision.Scribe.Api.Controllers;
using TaxVision.Testing.PlatformAuthorization;

namespace TaxVision.Scribe.Tests.Api;

/// <summary>Contrato con la consola de plataforma: los endpoints de Scribe que usa existen y traen lo que lee.</summary>
public sealed class PlatformConsoleContractTests
{
    [PlatformConsoleContractFact]
    public void Console_contract_matches_the_scribe_endpoints() =>
        PlatformConsoleContract.Verify("Scribe", typeof(EmailLayoutsController).Assembly);
}
