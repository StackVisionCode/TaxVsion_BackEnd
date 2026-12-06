using TaxVision.Auth.Api.Controllers;
using TaxVision.Testing.PlatformAuthorization;

namespace TaxVision.Auth.Tests.Api;

/// <summary>Contrato con la consola de plataforma: los endpoints de Auth que usa existen y traen lo que lee.</summary>
public sealed class PlatformConsoleContractTests
{
    [PlatformConsoleContractFact]
    public void Console_contract_matches_the_auth_endpoints() =>
        PlatformConsoleContract.Verify("Auth", typeof(PlatformOperatorsController).Assembly);
}
