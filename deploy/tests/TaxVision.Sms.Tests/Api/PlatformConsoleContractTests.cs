using TaxVision.Sms.Api.Controllers;
using TaxVision.Testing.PlatformAuthorization;

namespace TaxVision.Sms.Tests.Api;

/// <summary>Contrato con la consola de plataforma: los endpoints de Sms que usa existen y traen lo que lee.</summary>
public sealed class PlatformConsoleContractTests
{
    [PlatformConsoleContractFact]
    public void Console_contract_matches_the_sms_endpoints() =>
        PlatformConsoleContract.Verify("Sms", typeof(SmsAdminController).Assembly);
}
