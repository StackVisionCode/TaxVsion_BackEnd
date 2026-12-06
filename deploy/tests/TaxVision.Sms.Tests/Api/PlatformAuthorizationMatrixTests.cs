using TaxVision.Sms.Api.Controllers;
using TaxVision.Testing.PlatformAuthorization;
using Xunit;

namespace TaxVision.Sms.Tests.Api;

/// <summary>Tabla BOLA/BFLA: cada endpoint de plataforma de Sms niega al operador sin su permiso.</summary>
public sealed class PlatformAuthorizationMatrixTests
{
    [Fact]
    public async Task Every_platform_endpoint_denies_an_operator_without_its_permission() =>
        await PlatformAuthorizationMatrix.AssertAsync(typeof(SmsAdminController).Assembly);
}
