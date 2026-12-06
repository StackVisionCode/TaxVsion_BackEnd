using TaxVision.Testing.PlatformAuthorization;
using TaxVision.Wallet.Api.Controllers;
using Xunit;

namespace TaxVision.Wallet.Tests.Api;

/// <summary>Tabla BOLA/BFLA: cada endpoint de plataforma de Wallet niega al operador sin su permiso.</summary>
public sealed class PlatformAuthorizationMatrixTests
{
    [Fact]
    public async Task Every_platform_endpoint_denies_an_operator_without_its_permission() =>
        await PlatformAuthorizationMatrix.AssertAsync(typeof(InternalWalletController).Assembly);
}
