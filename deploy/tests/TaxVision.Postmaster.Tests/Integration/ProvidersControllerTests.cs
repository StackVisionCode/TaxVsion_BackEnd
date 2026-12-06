using System.Net;
using System.Net.Http.Headers;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using TaxVision.Testing.PlatformAuthorization;
using Xunit;

namespace TaxVision.Postmaster.Tests.Integration;

/// <summary>
/// C R-03: el estado del remitente de otra oficina no sale por la ruta de oficina; el tenant sale solo del token.
/// Host real con token de operador.
/// </summary>
public sealed class ProvidersControllerTests(PostmasterApiFactory factory) : IClassFixture<PostmasterApiFactory>
{
    // Con el «pasa todo» en Enforce el operador necesita sus permisos en la proyección.
    private readonly WebApplicationFactory<Program> granted = factory.WithWebHostBuilder(builder =>
        builder.ConfigureTestServices(services =>
            services.GrantDeclaredPermissionsToEveryUser(typeof(Program).Assembly)
        )
    );

    [Fact]
    public async Task Status_rejects_foreign_tenant_for_platform_admin()
    {
        var client = granted.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            JwtTestTokenFactory.Mint(factory, Guid.NewGuid(), Guid.NewGuid())
        );

        var response = await client.GetAsync($"/postmaster/providers/status?tenantId={Guid.NewGuid()}");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Status_of_the_own_tenant_still_answers()
    {
        var tenantId = Guid.NewGuid();
        var client = granted.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            JwtTestTokenFactory.Mint(factory, tenantId, Guid.NewGuid())
        );

        var response = await client.GetAsync($"/postmaster/providers/status?tenantId={tenantId}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
}
