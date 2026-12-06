using TaxVision.Customer.Api.Controllers;
using TaxVision.Testing.PlatformAuthorization;

namespace TaxVision.Customer.Tests.Api;

/// <summary>Contrato con la consola de plataforma: los endpoints de Customer que usa existen y traen lo que lee.</summary>
public sealed class PlatformConsoleContractTests
{
    [PlatformConsoleContractFact]
    public void Console_contract_matches_the_customer_endpoints() =>
        PlatformConsoleContract.Verify("Customer", typeof(CustomerAdminController).Assembly);
}
