using TaxVision.Gateway.Middleware;
using Xunit;

namespace TaxVision.Gateway.Tests.Middleware;

// SP-10: en producción no se aceptan orígenes de servidores de desarrollo; las apps móviles siguen entrando.
public sealed class CorsOriginPolicyTests
{
    private static readonly string[] Configured =
    [
        "http://localhost:4200",
        "http://127.0.0.1:4300",
        "http://localhost",
        "https://localhost",
        "capacitor://localhost",
        "ionic://localhost",
        "https://partner.example.com",
    ];

    [Theory]
    [InlineData("http://localhost:4200")]
    [InlineData("http://127.0.0.1:4300")]
    public void Production_drops_dev_server_origins(string origin)
    {
        var allowed = CorsOriginPolicy.ForEnvironment(Configured, isDevelopment: false);

        Assert.DoesNotContain(origin, allowed);
    }

    [Theory]
    [InlineData("http://localhost")]
    [InlineData("https://localhost")]
    [InlineData("capacitor://localhost")]
    [InlineData("ionic://localhost")]
    [InlineData("https://partner.example.com")]
    public void Production_keeps_mobile_app_and_real_origins(string origin)
    {
        var allowed = CorsOriginPolicy.ForEnvironment(Configured, isDevelopment: false);

        Assert.Contains(origin, allowed);
    }

    [Fact]
    public void Development_keeps_every_configured_origin()
    {
        Assert.Equal(Configured, CorsOriginPolicy.ForEnvironment(Configured, isDevelopment: true));
    }
}
