using TaxVision.Tenant.Api.Controllers;
using TaxVision.Testing.PlatformAuthorization;

namespace TaxVision.Tenant.Tests.Api;

/// <summary>Contrato con la consola de plataforma: los endpoints de Tenant que usa existen y traen lo que lee.</summary>
public sealed class PlatformConsoleContractTests
{
    [PlatformConsoleContractFact]
    public void Console_contract_matches_the_tenant_endpoints() =>
        PlatformConsoleContract.Verify("Tenant", typeof(PlatformTenantsController).Assembly);
}
