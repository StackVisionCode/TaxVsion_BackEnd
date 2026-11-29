using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using BuildingBlocks.Authorization;
using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using TaxVision.Scribe.Domain.Permissions;
using TaxVision.Scribe.Domain.RateLimiting;
using TaxVision.Scribe.Infrastructure.Persistence;
using Xunit;

namespace TaxVision.Scribe.Tests.Integration;

// SCR-SEC-01 por HTTP real: un Tenant Admin con el permiso de escritura no sustituye una plantilla de seguridad.
public sealed class TemplateOverrideHttpIntegrationTests(ScribeApiFactory factory) : IClassFixture<ScribeApiFactory>
{
    [Fact]
    public async Task Tenant_admin_token_gets_403_when_overriding_a_security_template()
    {
        var tenantId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        await SeedOfficeAdminAsync(tenantId, userId);
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            JwtTestTokenFactory.MintTenantAdmin(factory, tenantId, userId, permissionsVersion: 1)
        );

        var response = await client.PostAsJsonAsync(
            "/scribe/templates",
            new
            {
                Scope = "Tenant",
                TemplateKey = "auth.password_reset",
                Name = "Office reset",
                Description = (string?)null,
            }
        );

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("EmailTemplate.KeyNotOverridable", body.GetProperty("code").GetString());
        Assert.Equal("auth.password_reset", body.GetProperty("params").GetProperty("templateKey").GetString());
    }

    // El permiso viaja por la proyección local y el módulo por la de plan: las dos se siembran para esta oficina.
    private static async Task SeedOfficeAdminAsync(Guid tenantId, Guid userId)
    {
        await using var db = new ScribeDbContext(
            new DbContextOptionsBuilder<ScribeDbContext>()
                .UseSqlServer(ScribeIntegrationDatabase.ConnectionString)
                .Options,
            new NoTenant()
        );
        db.UserPermissionsProjections.Add(
            UserPermissionsProjection.Create(tenantId, userId, 1, [ScribePermissions.TemplatesWrite], [])
        );
        var plan = TenantPlanCodeProjection.Create(tenantId, "enterprise", 1);
        plan.ApplyIfNewer("enterprise", 2, ["documents"]);
        db.TenantPlanCodeProjections.Add(plan);
        await db.SaveChangesAsync();
    }

    private sealed class NoTenant : ITenantContext
    {
        public Guid TenantId => Guid.Empty;
        public bool HasTenant => false;

        public void SetTenant(Guid id) { }
    }
}
