using TaxVision.Notes.Api.Controllers;
using TaxVision.Testing.PlatformAuthorization;

namespace TaxVision.Notes.Tests.Api;

/// <summary>Contrato con la consola de plataforma: los endpoints de Notes que usa existen y traen lo que lee.</summary>
public sealed class PlatformConsoleContractTests
{
    [PlatformConsoleContractFact]
    public void Console_contract_matches_the_notes_endpoints() =>
        PlatformConsoleContract.Verify("Notes", typeof(NotesAdminController).Assembly);
}
