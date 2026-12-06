using TaxVision.CloudStorage.Api.Controllers;
using TaxVision.Testing.PlatformAuthorization;

namespace TaxVision.CloudStorage.Tests.Api;

/// <summary>Contrato con la consola de plataforma: los endpoints de CloudStorage que usa existen y traen lo que lee.</summary>
public sealed class PlatformConsoleContractTests
{
    [PlatformConsoleContractFact]
    public void Console_contract_matches_the_cloudStorage_endpoints() =>
        PlatformConsoleContract.Verify("CloudStorage", typeof(ContentModerationAdminController).Assembly);
}
