using TaxVision.Campaigns.Api.Controllers;
using TaxVision.Testing.PlatformAuthorization;
using Xunit;

namespace TaxVision.Campaigns.Tests.Api;

/// <summary>Tabla BOLA/BFLA: cada endpoint de plataforma de Campaigns niega al operador sin su permiso.</summary>
public sealed class PlatformAuthorizationMatrixTests
{
    [Fact]
    public async Task Every_platform_endpoint_denies_an_operator_without_its_permission() =>
        await PlatformAuthorizationMatrix.AssertAsync(typeof(CampaignChannelBlocksAdminController).Assembly);
}
