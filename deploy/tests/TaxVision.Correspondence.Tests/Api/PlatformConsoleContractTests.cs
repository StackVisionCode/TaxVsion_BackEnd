using TaxVision.Correspondence.Api.Controllers;
using TaxVision.Testing.PlatformAuthorization;

namespace TaxVision.Correspondence.Tests.Api;

/// <summary>Contrato con la consola de plataforma: los endpoints de Correspondence que usa existen y traen lo que lee.</summary>
public sealed class PlatformConsoleContractTests
{
    [PlatformConsoleContractFact]
    public void Console_contract_matches_the_correspondence_endpoints() =>
        PlatformConsoleContract.Verify("Correspondence", typeof(CorrespondenceAdminController).Assembly);
}
