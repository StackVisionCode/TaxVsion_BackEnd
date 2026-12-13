using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using BuildingBlocks.Authorization;
using BuildingBlocks.Tenancy;
using Microsoft.Extensions.DependencyInjection;
using TaxVision.Signature.Domain.Permissions;
using TaxVision.Signature.Infrastructure.Persistence;
using Xunit;

namespace TaxVision.Signature.Tests.Integration;

/// <summary>
/// Fase 4.7 del plan de rate limiting (Plan_Implementacion_Fases.md §4) — prueba end-to-end real
/// contra Signature.Api: SQL Server/Redis/RabbitMQ locales reales, sin mocks de infraestructura.
/// Un test por categoría real del inventario HTTP de este servicio (F, G) — mismo criterio de
/// cobertura que <c>TaxVision.CloudStorage.Tests.Integration.RateLimitIntegrationTests</c> (Fase
/// 4.6). El resto de las 47 acciones anotadas quedan fuera de este archivo por necesitar
/// fixtures más pesados (SignatureRequest/SignatureTemplate reales ya creados) — cubiertas por
/// inspección de código + el mismo evaluador ya verificado en Fase 4.1-4.6. Cada test method usa
/// un tenantId/userId nuevo (<see cref="Guid.NewGuid"/>) para no compartir contador de
/// <c>IRateCounter</c> con otra corrida — el contador vive en Redis y sobrevive al proceso de
/// test. Ambos endpoints devuelven 404/400 de negocio antes de llegar al límite (el tenant
/// sintético no tiene fila de <c>TenantSignatureSettings</c>) — irrelevante para el test, el
/// filtro de rate limit corre antes que la acción y cuenta cada request igual.
/// </summary>
public sealed class RateLimitIntegrationTests : IClassFixture<SignatureApiFactory>
{
    private readonly SignatureApiFactory factory;

    public RateLimitIntegrationTests(SignatureApiFactory factory) => this.factory = factory;

    [Fact]
    public async Task SettingsGet_trips_with_user_layer_and_limit_300()
    {
        var tenantId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var client = CreateAuthenticatedClient(tenantId, userId);

        var tripped = await FireUntilTrippedAsync(() => client.GetAsync("/signature/settings"), maxAttempts: 600);

        await AssertTripped(
            tripped,
            expectedPolicy: "signature.f.settings_read",
            expectedLayer: "user",
            expectedLimit: 300
        );
    }

    [Fact]
    public async Task SettingsPut_trips_with_user_layer_and_limit_60()
    {
        var tenantId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var client = CreateAuthenticatedClient(tenantId, userId);

        var body = new
        {
            AllowedVerificationChannels = new[] { "EmailOtp" },
            DefaultVerificationChannel = "EmailOtp",
            DefaultTokenExpirationHours = 72,
            RemindersEnabledByDefault = true,
            GenerateCertificateByDefault = true,
            DocumentLimits = new
            {
                MaxPdfBytes = 25_000_000L,
                MaxImageBytes = 10_000_000L,
                MaxPagesPerDocument = 50,
            },
            RetentionPolicy = new { RetentionYears = 7, AllowPurge = false },
        };

        var tripped = await FireUntilTrippedAsync(
            () => client.PutAsJsonAsync("/signature/settings", body),
            maxAttempts: 120
        );

        await AssertTripped(
            tripped,
            expectedPolicy: "signature.g.settings_manage",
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
        SeedPermission(tenantId, userId);
        var client = factory.CreateClient();
        var token = JwtTestTokenFactory.Mint(factory, tenantId, userId);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    // El rol de plataforma ya no salta el permiso: sin él, todo sale 403 antes de contar. Versión 0 = la del token.
    private void SeedPermission(Guid tenantId, Guid userId)
    {
        using var scope = factory.Services.CreateScope();
        if (scope.ServiceProvider.GetService<ITenantContext>() is { } tenantContext)
            tenantContext.SetTenant(tenantId);
        var db = scope.ServiceProvider.GetRequiredService<SignatureDbContext>();
        db.AuthzUserPermissionsProjections.Add(
            AuthzUserPermissionsProjection.Create(tenantId, userId, 0, [SignaturePermissions.SettingsManage], [])
        );
        db.SaveChanges();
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
