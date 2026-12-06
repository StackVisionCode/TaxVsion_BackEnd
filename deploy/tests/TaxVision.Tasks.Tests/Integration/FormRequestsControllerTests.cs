using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.Tokens;
using TaxVision.Testing.PlatformAuthorization;
using Wolverine;
using Xunit;

namespace TaxVision.Tasks.Tests.Integration;

/// <summary>
/// DV2-18: un operador no revela respuestas sensibles de un formulario aunque el «pasa todo» siga activo. Host real
/// con token de operador firmado con un secreto de prueba en memoria; el 403 debe ser el del actor.
/// </summary>
public sealed class FormRequestsControllerTests(FormRequestsControllerTests.OperatorTokenTasksApiFactory factory)
    : IClassFixture<FormRequestsControllerTests.OperatorTokenTasksApiFactory>
{
    [Fact]
    public async Task Reveal_sensitive_answer_excludes_platform_admin()
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", factory.OperatorToken());

        var response = await client.PostAsync(
            $"/tasks/forms/requests/{Guid.NewGuid()}/sensitive-answers/{Guid.NewGuid()}/reveal",
            content: null
        );

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("Authz.ActorTypeNotAllowed", body.RootElement.GetProperty("code").GetString());
    }

    /// <summary>Host real de Tasks con la clave JWT sustituida por un secreto HS256 de prueba (nunca uno real).</summary>
    public sealed class OperatorTokenTasksApiFactory : WebApplicationFactory<Program>
    {
        private readonly string _secret = Convert.ToBase64String(RandomNumberGenerator.GetBytes(48));

        public string OperatorToken()
        {
            var credentials = new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_secret)),
                SecurityAlgorithms.HmacSha256
            );
            var token = new JwtSecurityToken(
                issuer: "TaxVision.Auth",
                audience: "TaxVision.Services",
                claims:
                [
                    new Claim("sub", Guid.NewGuid().ToString()),
                    new Claim("tenant_id", Guid.NewGuid().ToString()),
                    new Claim("actor_type", "PlatformAdmin"),
                    new Claim(ClaimTypes.Role, "PlatformAdmin"),
                ],
                expires: DateTime.UtcNow.AddMinutes(30),
                signingCredentials: credentials
            );
            return new JwtSecurityTokenHandler().WriteToken(token);
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Development");
            // BB-10: base temporal; con la local compartiría los sobres de la flota.
            builder.UseSetting("ConnectionStrings:Default", TasksIntegrationDatabase.ConnectionString);
            builder.ConfigureAppConfiguration(
                (_, config) =>
                    config.AddInMemoryCollection(
                        new Dictionary<string, string?>
                        {
                            ["Jwt:PublicKeyPath"] = string.Empty,
                            ["Jwt:PublicKeyPem"] = string.Empty,
                            ["Jwt:Secret"] = _secret,
                        }
                    )
            );
            builder.ConfigureTestServices(services =>
            {
                services.DisableAllExternalWolverineTransports();
                // Con el «pasa todo» en Enforce: el operador tiene el permiso y aun así lo frena el actor.
                services.GrantDeclaredPermissionsToEveryUser(typeof(Program).Assembly);
                foreach (
                    var job in services
                        .Where(d =>
                            d.ServiceType == typeof(IHostedService)
                            && d.ImplementationType?.Namespace?.StartsWith("TaxVision.", StringComparison.Ordinal)
                                == true
                        )
                        .ToList()
                )
                    services.Remove(job);
            });
        }
    }
}
