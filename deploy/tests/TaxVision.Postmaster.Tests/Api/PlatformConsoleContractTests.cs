using TaxVision.Postmaster.Api.Controllers;
using TaxVision.Testing.PlatformAuthorization;

namespace TaxVision.Postmaster.Tests.Api;

/// <summary>Contrato con la consola de plataforma: los endpoints de Postmaster que usa existen y traen lo que lee.</summary>
public sealed class PlatformConsoleContractTests
{
    [PlatformConsoleContractFact]
    public void Console_contract_matches_the_postmaster_endpoints() =>
        PlatformConsoleContract.Verify("Postmaster", typeof(MessagesController).Assembly);
}
