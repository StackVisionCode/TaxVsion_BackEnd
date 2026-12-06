using TaxVision.PaymentApp.Api.Controllers;
using TaxVision.Testing.PlatformAuthorization;

namespace TaxVision.PaymentApp.Tests.Api;

/// <summary>Contrato con la consola de plataforma: los endpoints de PaymentApp que usa existen y traen lo que lee.</summary>
public sealed class PlatformConsoleContractTests
{
    [PlatformConsoleContractFact]
    public void Console_contract_matches_the_paymentApp_endpoints() =>
        PlatformConsoleContract.Verify("PaymentApp", typeof(PaymentAppAdminController).Assembly);
}
