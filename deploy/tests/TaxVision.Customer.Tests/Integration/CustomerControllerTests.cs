using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Xunit;

namespace TaxVision.Customer.Tests.Integration;

/// <summary>
/// DV2-18: un operador no revela el SSN/ITIN/EIN de un contribuyente aunque el «pasa todo» siga activo. Host real
/// con token de operador; el 403 debe ser el del actor (no un 404 del caso de uso).
/// </summary>
public sealed class CustomerControllerTests(CustomerApiFactory factory) : IClassFixture<CustomerApiFactory>
{
    [Fact]
    public async Task Reveal_tax_identifier_excludes_platform_admin()
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            JwtTestTokenFactory.Mint(factory, Guid.NewGuid(), Guid.NewGuid())
        );

        var response = await client.GetAsync($"/customers/{Guid.NewGuid()}/fiscal-profile/tax-identifier");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("Authz.ActorTypeNotAllowed", body.RootElement.GetProperty("code").GetString());
    }

    // DV2-23b: el CSV del directorio es solo del TenantAdmin; el operador recibe 403 del actor.
    [Fact]
    public async Task Directory_export_excludes_platform_admin()
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            JwtTestTokenFactory.Mint(factory, Guid.NewGuid(), Guid.NewGuid())
        );

        var response = await client.PostAsync("/customers/export", null);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("Authz.ActorTypeNotAllowed", body.RootElement.GetProperty("code").GetString());
    }
}
