using TaxVision.Signature.Api.Controllers;
using TaxVision.Testing.PlatformAuthorization;

namespace TaxVision.Signature.Tests.Api;

/// <summary>Contrato con la consola de plataforma: los endpoints de Signature que usa existen y traen lo que lee.</summary>
public sealed class PlatformConsoleContractTests
{
    [PlatformConsoleContractFact]
    public void Console_contract_matches_the_signature_endpoints() =>
        PlatformConsoleContract.Verify("Signature", typeof(SettingsController).Assembly);
}
