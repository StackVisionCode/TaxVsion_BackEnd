using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TaxVision.Billing.Infrastructure.Persistence;
using Xunit;

namespace TaxVision.Billing.Tests.Integration;

/// <summary>
/// Fase 4.11 del plan de rate limiting (Plan_Implementacion_Fases.md §4) — prueba end-to-end real
/// contra Billing.Api: SQL Server/Redis/RabbitMQ locales reales, sin mocks de infraestructura. Un
/// test por categoría real de este servicio (F, G) — mismo criterio de cobertura que
/// <c>TaxVision.Subscription.Tests.Integration.RateLimitIntegrationTests</c> (Fase 4.10). Los 5
/// endpoints restantes quedan cubiertos por inspección de código + el mismo evaluador ya
/// verificado en Fase 4.1-4.10. Cada test method usa un tenantId/userId nuevo
/// (<see cref="Guid.NewGuid"/>) para no compartir contador de <c>IRateCounter</c> con otra corrida
/// — el contador vive en Redis y sobrevive al proceso de test.
/// </summary>
[Collection(BillingTestDatabase.Collection)]
public sealed class RateLimitIntegrationTests : IClassFixture<BillingApiFactory>
{
    private readonly BillingApiFactory factory;

    public RateLimitIntegrationTests(BillingApiFactory factory) => this.factory = factory;

    // BIL-14: en Development los user-secrets podrían ganarle al valor del factory.
    [Fact]
    public void ApiHost_UsesTheTemporaryDatabase()
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<BillingDbContext>();

        var catalog = new SqlConnectionStringBuilder(db.Database.GetConnectionString()).InitialCatalog;

        Assert.Equal(BillingTestDatabase.DefaultName, catalog);
    }

    [Fact]
    public async Task ListInvoices_trips_with_user_layer_and_limit_300()
    {
        var tenantId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        // SP-36: las facturas de la oficina no admiten al operador; entra el administrador de la oficina.
        var client = CreateOfficeAdminClient(tenantId, userId);

        var tripped = await FireUntilTrippedAsync(() => client.GetAsync("/billing/invoices?take=10"), maxAttempts: 600);

        await AssertTripped(
            tripped,
            expectedPolicy: "billing.f.invoice_read",
            expectedLayer: "user",
            expectedLimit: 300
        );
    }

    [Fact]
    public async Task UpdateInvoiceSettings_trips_with_user_layer_and_limit_60()
    {
        var tenantId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var client = CreateAuthenticatedClient(tenantId, userId);

        var tripped = await FireUntilTrippedAsync(
            () => client.PutAsJsonAsync("/billing/invoice-settings", new { PaymentTerms = "Net30" }),
            maxAttempts: 120
        );

        await AssertTripped(
            tripped,
            expectedPolicy: "billing.g.issuer_profile_manage",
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
        var client = factory.CreateClient();
        var token = JwtTestTokenFactory.Mint(factory, tenantId, userId);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private HttpClient CreateOfficeAdminClient(Guid tenantId, Guid userId)
    {
        // Mint siembra los permisos de facturación del usuario; el token que se usa es el de TenantAdmin.
        _ = JwtTestTokenFactory.Mint(factory, tenantId, userId);
        var client = factory.CreateClient();
        var token = JwtTestTokenFactory.MintActor(factory, tenantId, userId, "TenantAdmin");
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
