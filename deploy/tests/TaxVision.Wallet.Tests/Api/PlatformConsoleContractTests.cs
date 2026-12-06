using TaxVision.Testing.PlatformAuthorization;
using TaxVision.Wallet.Api.Controllers;

namespace TaxVision.Wallet.Tests.Api;

/// <summary>Contrato con la consola de plataforma: los endpoints de Wallet que usa existen y traen lo que lee.</summary>
public sealed class PlatformConsoleContractTests
{
    [PlatformConsoleContractFact]
    public void Console_contract_matches_the_wallet_endpoints() =>
        PlatformConsoleContract.Verify("Wallet", typeof(PlatformWalletController).Assembly);
}
