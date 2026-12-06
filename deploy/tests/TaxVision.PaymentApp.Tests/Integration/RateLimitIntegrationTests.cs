using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using TaxVision.Testing.PlatformAuthorization;
using Xunit;

namespace TaxVision.PaymentApp.Tests.Integration;

/// <summary>
/// Fase 4.13 del plan de rate limiting (Plan_Implementacion_Fases.md §4) — prueba end-to-end real
/// contra PaymentApp.Api: SQL Server/Redis/RabbitMQ locales reales, sin mocks de infraestructura.
/// Un test por categoría real de este servicio (F, G) — mismo criterio de cobertura que
/// <c>TaxVision.Auth.Tests.Integration.RateLimitIntegrationTests</c> (Fase 4.12). Los 9 endpoints
/// [RateLimit] restantes y los 2 [RateLimitExempt] quedan cubiertos por inspección de código + el
/// mismo evaluador ya verificado en Fase 4.1-4.12. PaymentAppAdminController se eligió porque
/// PlatformAdmin bypassea [HasPermission] (Program.cs: "los admins pasan siempre"), así que un
/// tenant/user sintético nuevo no choca contra RBAC. Cada test method usa un tenantId/userId nuevo
/// (<see cref="Guid.NewGuid"/>) para no compartir contador de <c>IRateCounter</c> con otra corrida
/// — el contador vive en Redis y sobrevive al proceso de test.
/// </summary>
public sealed class RateLimitIntegrationTests : IClassFixture<PaymentAppApiFactory>
{
    private readonly PaymentAppApiFactory factory;
    private readonly WebApplicationFactory<Program> granted;

    public RateLimitIntegrationTests(PaymentAppApiFactory factory)
    {
        this.factory = factory;
        // Con el «pasa todo» en Enforce el operador necesita sus permisos en la proyección.
        granted = factory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
                services.GrantDeclaredPermissionsToEveryUser(typeof(Program).Assembly)
            )
        );
    }

    [Fact]
    public async Task SearchAllTenants_trips_with_user_layer_and_limit_300()
    {
        var tenantId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var client = CreateAuthenticatedClient(tenantId, userId);

        var tripped = await FireUntilTrippedAsync(
            () => client.GetAsync("/payments-app/admin/payments?page=1&pageSize=10"),
            maxAttempts: 600
        );

        await AssertTripped(
            tripped,
            expectedPolicy: "payment_app.f.admin_read",
            expectedLayer: "user",
            expectedLimit: 300
        );
    }

    [Fact]
    public async Task RepublishOnboardingResult_trips_with_user_layer_and_limit_60()
    {
        var tenantId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var client = CreateAuthenticatedClient(tenantId, userId);
        var paymentId = Guid.NewGuid();

        var tripped = await FireUntilTrippedAsync(
            () =>
                client.PostAsync(
                    $"/payments-app/admin/payments/{paymentId}/republish-onboarding-result",
                    content: null
                ),
            maxAttempts: 120
        );

        await AssertTripped(
            tripped,
            expectedPolicy: "payment_app.g.admin_manage",
            expectedLayer: "user",
            expectedLimit: 60
        );
    }

    /// <summary>
    /// Dispara requests hasta encontrar el primer 429 — no asume un índice fijo de disparo.
    /// Necesario desde que <see cref="TieredRateLimitEvaluator"/> honra el algoritmo declarado por
    /// la política (auditoría post-Fase-9, hallazgo #8): categorías Token bucket (F/G) toleran
    /// ráfaga y refillan de forma continua mientras corre el loop — un test secuencial de N
    /// requests reales (con I/O real a SQL/Redis) puede tardar más de 1 segundo en completar N
    /// vueltas, y ese tiempo real transcurrido regala tokens nuevos, corriendo el punto de disparo
    /// más allá de N. El margen (maxAttempts &gt; limit) cubre ese refill esperado sin dejar de
    /// verificar que el límite se aplica de verdad.
    /// </summary>
    private static async Task<HttpResponseMessage> FireUntilTrippedAsync(
        Func<Task<HttpResponseMessage>> send,
        int maxAttempts
    )
    {
        for (var i = 0; i < maxAttempts; i++)
        {
            var response = await send().ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
                return response;
        }

        throw new InvalidOperationException($"Rate limit did not trip within {maxAttempts} attempts.");
    }

    private HttpClient CreateAuthenticatedClient(Guid tenantId, Guid userId)
    {
        var client = granted.CreateClient();
        var token = JwtTestTokenFactory.Mint(factory, tenantId, userId);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private static async Task AssertTripped(
        HttpResponseMessage response,
        string expectedPolicy,
        string expectedLayer,
        int expectedLimit
    )
    {
        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);

        Assert.True(response.Headers.TryGetValues("Retry-After", out _), "Retry-After header missing.");
        Assert.Equal(expectedPolicy, response.Headers.GetValues("X-RateLimit-Policy").Single());
        Assert.Equal(expectedLayer, response.Headers.GetValues("X-RateLimit-Layer").Single());
        Assert.Equal(expectedLimit.ToString(), response.Headers.GetValues("X-RateLimit-Limit").Single());
        Assert.Equal("0", response.Headers.GetValues("X-RateLimit-Remaining").Single());
        Assert.True(response.Headers.TryGetValues("X-RateLimit-Reset", out _), "X-RateLimit-Reset header missing.");

        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("RateLimit.Exceeded", body.GetProperty("code").GetString());
        Assert.Equal(expectedPolicy, body.GetProperty("policy").GetString());
        Assert.Equal(expectedLayer, body.GetProperty("layer").GetString());
    }
}
