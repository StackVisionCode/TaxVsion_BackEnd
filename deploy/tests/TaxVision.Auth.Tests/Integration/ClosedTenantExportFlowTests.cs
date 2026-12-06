using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Tenancy;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Domain.Tenants;
using TaxVision.Auth.Domain.Terms;
using TaxVision.Auth.Domain.Users;
using TaxVision.Auth.Infrastructure.Persistence;

namespace TaxVision.Auth.Tests.Integration;

/// <summary>
/// V2-F5-L12 contra el host real de Auth (base temporal): con la bandera encendida, el TenantAdmin de una oficina
/// cerrada entra por el login central con la marca de solo exportación, y ese token solo sirve para el ZIP de
/// archivos y el CSV de formularios (y el resto del inventario). El empleado no entra y, al vencer la ventana, nadie
/// renueva.
/// </summary>
public sealed class ClosedTenantExportFlowTests : IClassFixture<AuthApiFactory>
{
    private const string Password = "Export-Window-Password-1!";
    private readonly WebApplicationFactory<Program> _factory;
    private readonly string _suffix = Guid.NewGuid().ToString("N")[..10];

    public ClosedTenantExportFlowTests(AuthApiFactory factory) =>
        _factory = factory.WithWebHostBuilder(builder =>
            builder.ConfigureAppConfiguration(
                (_, config) =>
                    config.AddInMemoryCollection(
                        new Dictionary<string, string?>
                        {
                            ["Jwt:PrivateKeyPath"] = string.Empty,
                            ["Jwt:PrivateKeyPem"] = string.Empty,
                            ["ClosedTenantExport:Enabled"] = "true",
                            // El MFA va por su lado (MfaEnrollmentSessionTests); aquí estorbaría el vale directo.
                            ["Mfa:Enforced"] = "false",
                        }
                    )
            )
        );

    [Fact(Timeout = 120_000)]
    public async Task Admin_downloads_zip_and_form_report_inside_window()
    {
        var tenant = await SeedClosedOfficeAsync(DateTime.UtcNow.AddDays(30));
        var adminEmail = await SeedUserAsync(tenant.Id, "admin", UserActorType.TenantAdmin);
        await SeedTermsAcceptanceAsync(tenant.Id);
        var employeeEmail = await SeedUserAsync(tenant.Id, "staff", UserActorType.TenantEmployee);
        var client = _factory.CreateClient();

        var discovered = await ReadAsync(
            await client.PostAsJsonAsync("/auth/discover-login", new { email = adminEmail, password = Password })
        );
        var session = await ReadAsync(
            await client.PostAsJsonAsync(
                "/auth/session/from-ticket",
                new { ticket = discovered.GetProperty("ticket").GetString() }
            )
        );
        var access = session.GetProperty("accessToken").GetString()!;
        var refresh = session.GetProperty("refreshToken").GetString()!;

        Assert.Equal(ClosedTenantExportAccess.ExportOnly, ClaimOf(access, ClosedTenantExportAccess.ClaimType));
        Assert.Equal(tenant.Id.ToString(), ClaimOf(access, "tenant_id"));
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(client, HttpMethod.Get, "/auth/me", access)).StatusCode);
        // Lo que ese token abre en el Gateway y en cada servicio: el ZIP de archivos y el CSV de formularios, sí.
        Assert.True(ClosedTenantExportAccess.IsAllowed("POST", "/storage/files/zip"));
        Assert.True(ClosedTenantExportAccess.IsAllowed("GET", "/tasks/forms/reports/export"));
        Assert.False(ClosedTenantExportAccess.IsAllowed("GET", "/storage/files"));

        // El inicio de sesión en modo exportación queda en la auditoría de la oficina.
        await using (var db = NewContext(tenant.Id))
            Assert.True(
                await db
                    .AuthAuditLogs.IgnoreQueryFilters()
                    .AnyAsync(log => log.TenantId == tenant.Id && log.Action == "auth.login.export_only")
            );

        // La renovación dentro de la ventana conserva la marca.
        var renewed = await ReadAsync(await client.PostAsJsonAsync("/auth/refresh", new { refreshToken = refresh }));
        Assert.Equal(
            ClosedTenantExportAccess.ExportOnly,
            ClaimOf(renewed.GetProperty("accessToken").GetString()!, ClosedTenantExportAccess.ClaimType)
        );

        // El empleado de la misma oficina no entra.
        var employee = await client.PostAsJsonAsync(
            "/auth/discover-login",
            new { email = employeeEmail, password = Password }
        );
        Assert.Equal(HttpStatusCode.Unauthorized, employee.StatusCode);

        // Ventana vencida (dato de prueba): nadie renueva.
        await using (var db = NewContext(tenant.Id))
        {
            var stored = await db.Tenants.SingleAsync(value => value.Id == tenant.Id);
            stored.SetExportWindow(DateTime.UtcNow.AddMinutes(-1));
            await db.SaveChangesAsync();
        }
        var expired = await client.PostAsJsonAsync(
            "/auth/refresh",
            new { refreshToken = renewed.GetProperty("refreshToken").GetString() }
        );
        Assert.False(expired.IsSuccessStatusCode);
        Assert.Contains("Tenant.Inactive", await expired.Content.ReadAsStringAsync());
    }

    private async Task<Tenant> SeedClosedOfficeAsync(DateTime windowEndsAtUtc)
    {
        var tenant = Tenant
            .Register(Guid.NewGuid(), "Closed office", $"c{_suffix}", TenantKind.Customer, "America/New_York")
            .Value;
        tenant.SetActive(false);
        tenant.SetExportWindow(windowEndsAtUtc);
        await using var db = NewContext(tenant.Id);
        db.Add(tenant);
        await db.SaveChangesAsync();
        return tenant;
    }

    // La oficina aceptó los términos vigentes mientras estaba activa; si no, /auth/me responde 409.
    private async Task SeedTermsAcceptanceAsync(Guid tenantId)
    {
        TermsVersion? current;
        using (var scope = _factory.Services.CreateScope())
            current = await scope
                .ServiceProvider.GetRequiredService<ITermsVersionRepository>()
                .GetCurrentAsync(TermsKind.TermsOfService, "en-US", DateTime.UtcNow);
        if (current is null)
            return;

        await using var db = NewContext(tenantId);
        db.TenantTermsAcceptances.Add(
            TenantTermsAcceptance.Accept(
                tenantId,
                Guid.NewGuid(),
                current.Version,
                current.Id,
                current.ContentHash,
                "test",
                null,
                null,
                DateTime.UtcNow
            )
        );
        await db.SaveChangesAsync();
    }

    private async Task<string> SeedUserAsync(Guid tenantId, string name, UserActorType actorType)
    {
        string hash;
        using (var scope = _factory.Services.CreateScope())
            hash = scope.ServiceProvider.GetRequiredService<IPasswordHasher>().Hash(Password);

        var email = $"{name}{_suffix}@example.test";
        var user = User.Register(tenantId, "Test", name, email, hash, actorType).Value;
        await using var db = NewContext(tenantId);
        db.Users.Add(user);
        await db.SaveChangesAsync();
        return email;
    }

    private static async Task<HttpResponseMessage> SendAsync(
        HttpClient client,
        HttpMethod method,
        string path,
        string bearer
    )
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        return await client.SendAsync(request);
    }

    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {text}");
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    private static string? ClaimOf(string jwt, string type) =>
        new JwtSecurityTokenHandler().ReadJwtToken(jwt).Claims.FirstOrDefault(claim => claim.Type == type)?.Value;

    private static AuthDbContext NewContext(Guid tenantId) =>
        new(
            new DbContextOptionsBuilder<AuthDbContext>().UseSqlServer(AuthIntegrationDatabase.ConnectionString).Options,
            new FixedTenant(tenantId)
        );

    private sealed class FixedTenant(Guid tenantId) : ITenantContext
    {
        public Guid TenantId => tenantId;
        public bool HasTenant => tenantId != Guid.Empty;

        public void SetTenant(Guid id) { }
    }
}
