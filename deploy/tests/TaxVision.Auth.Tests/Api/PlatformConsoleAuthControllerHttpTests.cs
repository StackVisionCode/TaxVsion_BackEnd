using System.Net;
using System.Net.Http.Json;
using TaxVision.Auth.Tests.Architecture;

namespace TaxVision.Auth.Tests.Api;

/// <summary>
/// Refresh de la consola por HTTP real: la validación de ASP.NET no puede exigir el cuerpo, porque la consola
/// manda `{}` y el refresh viaja en la cookie. Sin cookie responde 401, nunca 400.
/// </summary>
public sealed class PlatformConsoleAuthControllerHttpTests(AuthRoutingHostFactory factory)
    : IClassFixture<AuthRoutingHostFactory>
{
    [Theory]
    [InlineData("{}")]
    [InlineData("")]
    public async Task Refresh_does_not_require_a_body(string body)
    {
        using var client = factory.CreateClient();
        using var content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");

        var response = await client.PostAsync("/auth/platform/console/refresh", content);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        var error = await response.Content.ReadFromJsonAsync<ErrorBody>();
        Assert.Equal("Auth.InvalidRefreshToken", error?.Code);
    }

    private sealed record ErrorBody(string? Code);
}
