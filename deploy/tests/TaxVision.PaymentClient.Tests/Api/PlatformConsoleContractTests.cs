using TaxVision.PaymentClient.Api.Controllers.Internal;
using TaxVision.Testing.PlatformAuthorization;

namespace TaxVision.PaymentClient.Tests.Api;

/// <summary>Contrato con la consola de plataforma: los endpoints de PaymentClient que usa existen y traen lo que lee.</summary>
public sealed class PlatformConsoleContractTests
{
    [PlatformConsoleContractFact]
    public void Console_contract_matches_the_paymentClient_endpoints() =>
        PlatformConsoleContract.Verify("PaymentClient", typeof(InternalPayablesController).Assembly);
}
