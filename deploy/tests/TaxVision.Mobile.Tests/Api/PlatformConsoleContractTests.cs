using TaxVision.Mobile.Api.Controllers;
using TaxVision.Testing.PlatformAuthorization;

namespace TaxVision.Mobile.Tests.Api;

/// <summary>Contrato con la consola de plataforma: los endpoints de Mobile que usa existen y traen lo que lee.</summary>
public sealed class PlatformConsoleContractTests
{
    [PlatformConsoleContractFact]
    public void Console_contract_matches_the_mobile_endpoints() =>
        PlatformConsoleContract.Verify("Mobile", typeof(MobileAppAccessPolicyController).Assembly);
}
