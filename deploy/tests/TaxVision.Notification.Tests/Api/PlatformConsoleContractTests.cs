using TaxVision.Notification.Api.Controllers;
using TaxVision.Testing.PlatformAuthorization;

namespace TaxVision.Notification.Tests.Api;

/// <summary>Contrato con la consola de plataforma: los endpoints de Notification que usa existen y traen lo que lee.</summary>
public sealed class PlatformConsoleContractTests
{
    [PlatformConsoleContractFact]
    public void Console_contract_matches_the_notification_endpoints() =>
        PlatformConsoleContract.Verify("Notification", typeof(EmailAccountsAdminController).Assembly);
}
