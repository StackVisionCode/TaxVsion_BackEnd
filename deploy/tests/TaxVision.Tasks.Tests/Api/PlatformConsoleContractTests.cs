using TaxVision.Tasks.Api.Controllers.ClientForms;
using TaxVision.Testing.PlatformAuthorization;

namespace TaxVision.Tasks.Tests.Api;

/// <summary>Contrato con la consola de plataforma: los endpoints de Tasks que usa existen y traen lo que lee.</summary>
public sealed class PlatformConsoleContractTests
{
    [PlatformConsoleContractFact]
    public void Console_contract_matches_the_tasks_endpoints() =>
        PlatformConsoleContract.Verify("Tasks", typeof(ConsentNoticesController).Assembly);
}
