using System.Net;
using System.Net.Http.Headers;
using BuildingBlocks.Authorization;
using BuildingBlocks.Tenancy;
using BuildingBlocks.TenantTimeZones;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TaxVision.Subscription.Infrastructure.Persistence;

namespace TaxVision.Subscription.Tests.Integration;

/// <summary>
/// Guard de oficina por HTTP, con el host real y la base local: la oficina de plataforma y una inexistente dan el mismo
/// 404; una oficina de la proyección pasa. Solo lecturas.
/// </summary>
public sealed class PlatformTenantRouteGuardHttpIntegrationTests(SubscriptionApiFactory factory)
    : IClassFixture<SubscriptionApiFactory>
{
    [Fact]
    public async Task Platform_tenant_and_unknown_tenant_get_the_same_404()
    {
        using var grant = Grant(out var client);

        var platform = await client.GetAsync($"admin/subscription/tenants/{PlatformTenant.Id}/overrides");
        var unknown = await client.GetAsync($"admin/subscription/tenants/{Guid.NewGuid()}/overrides");

        Assert.Equal(HttpStatusCode.NotFound, platform.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal(await platform.Content.ReadAsStringAsync(), await unknown.Content.ReadAsStringAsync());
        Assert.Contains("Tenant.NotFound", await platform.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task A_projected_customer_tenant_passes()
    {
        Guid? customer;
        using (var scope = factory.Services.CreateScope())
        {
            customer = await scope
                .ServiceProvider.GetRequiredService<SubscriptionDbContext>()
                .Set<TenantTimeZoneProjection>()
                .IgnoreQueryFilters()
                .AsNoTracking()
                .Where(p => p.TenantId != PlatformTenant.Id)
                .Select(p => (Guid?)p.TenantId)
                .FirstOrDefaultAsync();
        }
        Assert.True(customer is not null, "The local office projection is empty.");

        using var grant = Grant(out var client);
        var response = await client.GetAsync($"admin/subscription/tenants/{customer}/overrides");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private TestPermissionGrant Grant(out HttpClient client)
    {
        var userId = Guid.NewGuid();
        client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            JwtTestTokenFactory.Mint(factory, PlatformTenant.Id, userId, "PlatformAdmin", reauthenticated: true)
        );
        return TestPermissionGrant.Give(factory, PlatformTenant.Id, userId, PlatformPermissions.SubscriptionsRead);
    }
}
