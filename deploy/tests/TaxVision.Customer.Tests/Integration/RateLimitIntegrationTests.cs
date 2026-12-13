using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using BuildingBlocks.Authorization;
using BuildingBlocks.Permissions;
using BuildingBlocks.RateLimiting;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace TaxVision.Customer.Tests.Integration;

/// <summary>
/// Fase 3 del plan de rate limiting (Plan_Implementacion_Fases.md §6.3) — prueba end-to-end real
/// contra Customer.Api: SQL Server/Redis/RabbitMQ locales reales, sin mocks de infraestructura.
/// Cada test method usa un tenantId/userId nuevo (<see cref="Guid.NewGuid"/>) para no compartir
/// contador de <c>IRateCounter</c> con otra corrida — el contador vive en Redis y sobrevive al
/// proceso de test.
/// </summary>
public sealed class RateLimitIntegrationTests : IClassFixture<CustomerApiFactory>
{
    private readonly CustomerApiFactory factory;

    public RateLimitIntegrationTests(CustomerApiFactory factory) => this.factory = factory;

    [Fact]
    public async Task CustomerCreate_trips_with_user_layer_at_its_catalog_limit()
    {
        var tenantId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var client = CreateAuthenticatedClient(tenantId, userId);

        var tripped = await FireUntilTrippedAsync(
            () =>
                client.PostAsJsonAsync(
                    "/customers",
                    new
                    {
                        Kind = "Individual",
                        FirstName = "RateLimit",
                        LastName = "Tester",
                        PrimaryEmail = "ratelimit.create.test@ratelimit-test.local",
                        Language = "En",
                    }
                ),
            maxAttempts: 2 * BaseLimit("customer.g.create")
        );

        await AssertTripped(tripped, expectedPolicy: "customer.g.create", expectedLayer: "user");
    }

    [Fact]
    public async Task CustomerGetById_trips_with_user_layer_at_its_catalog_limit()
    {
        var tenantId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var client = CreateAuthenticatedClient(tenantId, userId);
        var randomCustomerId = Guid.NewGuid();

        var tripped = await FireUntilTrippedAsync(
            () => client.GetAsync($"/customers/{randomCustomerId}"),
            maxAttempts: 2 * BaseLimit("customer.f.get")
        );

        await AssertTripped(tripped, expectedPolicy: "customer.f.get", expectedLayer: "user");
    }

    [Fact]
    public async Task CustomerSearchByBody_trips_with_user_layer_at_the_search_policy_limit()
    {
        // POST /customers/search comparte política (y contador) con GET /customers.
        var tenantId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var client = CreateAuthenticatedClient(tenantId, userId);

        var first = await client.PostAsJsonAsync(
            "/customers/search",
            new
            {
                Term = "ratelimit.search@ratelimit-test.local",
                Status = "NotArchived",
                Page = 1,
                Size = 20,
            }
        );
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal("no-store", first.Headers.CacheControl?.ToString());

        var tripped = await FireUntilTrippedAsync(
            () => client.PostAsJsonAsync("/customers/search", new { Term = "ratelimit" }),
            maxAttempts: 2 * BaseLimit("customer.h.search")
        );

        await AssertTripped(tripped, expectedPolicy: "customer.h.search", expectedLayer: "user");
    }

    [Fact]
    public async Task FiscalReveal_trips_with_user_layer_at_its_catalog_limit()
    {
        // DV2-18: el operador ya no llega al revelado; lo prueba un TenantAdmin con el permiso en su proyección.
        var tenantId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        using (var scope = factory.Services.CreateScope())
            await scope
                .ServiceProvider.GetRequiredService<IUserPermissionsProjectionWriter>()
                .PersistSnapshotAsync(
                    tenantId,
                    userId,
                    new RemotePermissionsSnapshot(1, [CustomersPermissions.FiscalProfileReveal], [])
                );
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            JwtTestTokenFactory.MintOffice(factory, tenantId, userId, "TenantAdmin", permissionsVersion: 1)
        );
        var randomCustomerId = Guid.NewGuid();

        var tripped = await FireUntilTrippedAsync(
            () => client.GetAsync($"/customers/{randomCustomerId}/fiscal-profile/tax-identifier"),
            maxAttempts: BaseLimit("customer.n.fiscal_reveal") + 5
        );

        await AssertTripped(tripped, expectedPolicy: "customer.n.fiscal_reveal", expectedLayer: "user");
    }

    [Fact]
    public async Task CustomerUpdate_trips_with_user_layer_at_its_catalog_limit()
    {
        // Fase 4.1: customer.g.write es compartida por los ~17 endpoints de escritura simple
        // sobre un customer existente — este test prueba el wiring vía PATCH /customers/{id}
        // (un id inexistente igual cuenta, el filtro corre antes que el handler).
        var tenantId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var client = CreateAuthenticatedClient(tenantId, userId);
        var randomCustomerId = Guid.NewGuid();

        var tripped = await FireUntilTrippedAsync(
            () =>
                client.PatchAsJsonAsync(
                    $"/customers/{randomCustomerId}",
                    new { Language = "En", PrimaryEmail = "ratelimit.update.test@ratelimit-test.local" }
                ),
            maxAttempts: 2 * BaseLimit("customer.g.write")
        );

        await AssertTripped(tripped, expectedPolicy: "customer.g.write", expectedLayer: "user");
    }

    [Fact]
    public async Task BulkStatusChange_trips_with_user_layer_at_its_catalog_limit()
    {
        var tenantId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var client = CreateAuthenticatedClient(tenantId, userId);

        var tripped = await FireUntilTrippedAsync(
            () =>
                client.PostAsJsonAsync(
                    "/customers/bulk/activate",
                    new { CustomerIds = new[] { Guid.NewGuid() }, Reason = (string?)null }
                ),
            maxAttempts: BaseLimit("customer.i.bulk_status_change") + 10
        );

        await AssertTripped(tripped, expectedPolicy: "customer.i.bulk_status_change", expectedLayer: "user");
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
        HttpResponseMessage? last = null;
        for (var i = 0; i < maxAttempts; i++)
        {
            last = await send().ConfigureAwait(false);
            if (last.StatusCode == HttpStatusCode.TooManyRequests)
                return last;
        }

        // El último estado y cuerpo dicen por qué no se llegó al límite (p. ej. un 403 antes del limitador).
        var body = last is null ? "" : await last.Content.ReadAsStringAsync().ConfigureAwait(false);
        throw new InvalidOperationException(
            $"Rate limit did not trip within {maxAttempts} attempts. Last: {(int?)last?.StatusCode} {body}"
        );
    }

    private HttpClient CreateAuthenticatedClient(Guid tenantId, Guid userId)
    {
        var client = factory.CreateClient();
        var token = JwtTestTokenFactory.Mint(factory, tenantId, userId);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    /// <summary>
    /// El cupo sale del catálogo, no de un número copiado: el tenant de prueba no tiene plan, así que
    /// el efectivo es la base de la política. Antes los números fijos quedaron viejos al ajustar las cuotas.
    /// </summary>
    private static int BaseLimit(string policy) => RateLimitPolicyCatalog.GetByName(policy).BaseQuotaPerMinute;

    private static async Task AssertTripped(HttpResponseMessage response, string expectedPolicy, string expectedLayer)
    {
        var expectedLimit = BaseLimit(expectedPolicy);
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
