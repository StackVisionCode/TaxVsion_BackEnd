using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using BuildingBlocks.Authorization;
using BuildingBlocks.Infrastructure.RateLimiting;
using BuildingBlocks.RateLimiting;
using BuildingBlocks.Tenancy;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.IdentityModel.Tokens;
using TaxVision.Mobile.Application.Trips;
using TaxVision.Mobile.Application.Vehicles;
using TaxVision.Mobile.Domain.Access;
using TaxVision.Mobile.Domain.Projections;
using TaxVision.Mobile.Infrastructure.Persistence;
using Wolverine;

namespace TaxVision.Mobile.Tests.Integration;

/// <summary>
/// Con SQL real y la política en <c>Enforce</c> (valor inicial): un token web no entra a la app, y en gracia se acepta lo
/// previo a la pérdida y se rechaza lo nuevo con <c>state = Grace</c>.
/// </summary>
public sealed class MobileAppAccessApiIntegrationTests
{
    private const string Key = "mobile-tracking-tests-signing-key-only-at-least-sixty-four-characters";
    private static readonly string[] Portal =
    [
        MobilePermissions.TripsRead,
        MobilePermissions.TripsManage,
        MobilePermissions.TripsSync,
        MobilePermissions.VehiclesRead,
        MobilePermissions.VehiclesManage,
    ];

    [Fact]
    public async Task A_web_token_cannot_use_the_mobile_api()
    {
        var (tenant, customer, user) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await SeedPermissionsAsync(tenant, user);
        using var factory = Factory();
        using var client = Client(factory, tenant, customer, user, "client_portal");

        using var response = await client.GetAsync("/mobile/trips");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("Authz.ApplicationNotAllowed", await CodeAsync(response));
    }

    [Fact]
    public async Task In_grace_previous_trips_sync_and_new_ones_are_rejected()
    {
        var (tenant, customer, user) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await SeedPermissionsAsync(tenant, user);
        using var factory = Factory();
        using var client = Client(factory, tenant, customer, user, "client_mobile");
        var now = DateTimeOffset.UtcNow;
        var vehicle = (
            await (
                await client.PostAsJsonAsync("/mobile/vehicles", new VehicleInput("GRACE-1"))
            ).Content.ReadFromJsonAsync<VehicleResponse>()
        )!;
        var lostAt = now.AddDays(-1).UtcDateTime;
        await LoseTheAppAsync(tenant, lostAt);

        var before = await client.PostAsJsonAsync("/mobile/trips", Start(vehicle.Id, now.AddDays(-2)));
        Assert.Equal(HttpStatusCode.Created, before.StatusCode);
        var trip = (await before.Content.ReadFromJsonAsync<TripResponse>())!;
        using var complete = await client.PostAsJsonAsync(
            $"/mobile/trips/{trip.Id}/complete",
            new TrackingInput(2, now.AddDays(-2).AddMinutes(10), [])
        );
        Assert.Equal(HttpStatusCode.OK, complete.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/mobile/trips")).StatusCode);

        using var fresh = await client.PostAsJsonAsync("/mobile/trips", Start(vehicle.Id, now));
        Assert.Equal(HttpStatusCode.Forbidden, fresh.StatusCode);
        using var body = JsonDocument.Parse(await fresh.Content.ReadAsStringAsync());
        Assert.Equal(MobileAppAccessErrors.Code, body.RootElement.GetProperty("code").GetString());
        Assert.Equal("Grace", body.RootElement.GetProperty("params").GetProperty("state").GetString());

        using var newVehicle = await client.PostAsJsonAsync("/mobile/vehicles", new VehicleInput("GRACE-2"));
        Assert.Equal(HttpStatusCode.Forbidden, newVehicle.StatusCode);
    }

    private static StartTripInput Start(Guid vehicle, DateTimeOffset at) =>
        new(Guid.NewGuid(), vehicle, "business", at, new(0, at, 40, -74, 5));

    private static async Task<string?> CodeAsync(HttpResponseMessage response)
    {
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return body.RootElement.GetProperty("code").GetString();
    }

    private static async Task LoseTheAppAsync(Guid tenant, DateTime lostAt)
    {
        await using var db = Db();
        // Oficina que ya tenía la app (revisión 1) y la pierde (revisión 2): abre la gracia.
        var access = MobileAppAccess.Create(tenant, lostAt);
        access.ApplyEntitlement(true, 1, true, lostAt.AddDays(-30), lostAt.AddDays(-30));
        access.ApplyEntitlement(false, 2, true, lostAt, lostAt);
        db.MobileAppAccess.Add(access);
        await db.SaveChangesAsync();
    }

    private static async Task SeedPermissionsAsync(Guid tenant, Guid user)
    {
        await using var db = Db();
        db.UserPermissionsProjections.Add(
            UserPermissionsProjection.Create(tenant, user, 1, Portal, [], DateTime.UtcNow)
        );
        await db.SaveChangesAsync();
    }

    private static MobileDbContext Db() =>
        new(
            new DbContextOptionsBuilder<MobileDbContext>()
                .UseSqlServer(MobileIntegrationDatabase.ConnectionString)
                .Options,
            new NoTenant()
        );

    private static HttpClient Client(
        WebApplicationFactory<Program> factory,
        Guid tenant,
        Guid customer,
        Guid user,
        string app
    )
    {
        var client = factory.CreateClient(new() { BaseAddress = new Uri("https://localhost") });
        var jwt = new JwtSecurityToken(
            "TaxVision.Auth",
            "TaxVision.Services",
            [
                new Claim("sub", user.ToString()),
                new Claim("tenant_id", tenant.ToString()),
                new Claim("customer_id", customer.ToString()),
                new Claim("actor_type", "CustomerPortal"),
                new Claim("perm_v", "1"),
                new Claim("app", app),
            ],
            expires: DateTime.UtcNow.AddMinutes(5),
            signingCredentials: new(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(Key)),
                SecurityAlgorithms.HmacSha256
            )
        );
        client.DefaultRequestHeaders.Authorization = new("Bearer", new JwtSecurityTokenHandler().WriteToken(jwt));
        return client;
    }

    private static WebApplicationFactory<Program> Factory() =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            builder.UseSetting("ConnectionStrings:Default", MobileIntegrationDatabase.ConnectionString);
            builder.UseSetting("ConnectionStrings:Redis", "127.0.0.1:1,abortConnect=false");
            builder.UseSetting("RabbitMq:Uri", "amqp://guest:guest@127.0.0.1:1");
            builder.UseSetting("Jwt:Secret", Key);
            builder.ConfigureTestServices(s =>
            {
                s.DisableAllExternalWolverineTransports();
                s.RemoveAll<IRateCounter>();
                s.AddSingleton<IRateCounter, Counter>();
                s.RemoveAll<BuildingBlocks.Caching.ICacheService>();
                s.AddSingleton<BuildingBlocks.Caching.ICacheService, NoOpCache>();
            });
        });

    private sealed class NoTenant : ITenantContext
    {
        public Guid TenantId => Guid.Empty;
        public bool HasTenant => false;

        public void SetTenant(Guid id) { }
    }

    private sealed class NoOpCache : BuildingBlocks.Caching.ICacheService
    {
        public Task<T?> GetAsync<T>(string key, CancellationToken ct = default) => Task.FromResult(default(T));

        public Task SetAsync<T>(string key, T value, TimeSpan? ttl = null, CancellationToken ct = default) =>
            Task.CompletedTask;

        public Task RemoveAsync(string key, CancellationToken ct = default) => Task.CompletedTask;

        public Task<T> GetOrCreateAsync<T>(
            string key,
            Func<CancellationToken, Task<T>> factory,
            TimeSpan? ttl = null,
            CancellationToken ct = default
        ) => factory(ct);
    }

    private sealed class Counter : IRateCounter
    {
        public Task<long> IncrementAndGetAsync(RateCounterKey key, TimeSpan window, CancellationToken ct = default) =>
            Task.FromResult(1L);
    }
}
