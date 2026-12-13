extern alias BbTesting;

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using BbTesting::TaxVision.BuildingBlocks.Testing.Integration;
using BuildingBlocks.Tenancy;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.SqlClient;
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
/// F0-18 (SP-40) contra el host real de Auth: el empleado y el cliente aceptan su propio texto y queda la prueba
/// (versión, huella, IP, navegador, equipo y sesión); lo pendiente de la oficina no bloquea al cliente. Base propia:
/// publicar estos textos en la compartida bloquearía a las demás pruebas.
/// </summary>
public sealed class UserTermsAcceptanceFlowTests : IClassFixture<AuthApiFactory>
{
    private const string Password = "User-Terms-Password-1!";
    private const string ClientIp = "203.0.113.45";
    private const string Browser =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/143.0.0.0 Safari/537.36";
    private static readonly string Hash = new('b', 64);

    private static readonly TemporaryTestDatabase Database = new(
        "auth_user_terms",
        () =>
            Environment.GetEnvironmentVariable("AUTH_DB_CONNECTION")
            ?? new ConfigurationBuilder()
                .AddUserSecrets("c9f518b8-3374-4abd-a7b6-f0b20cb0877f")
                .Build()
                .GetConnectionString("Default")
            ?? throw new InvalidOperationException("Set AUTH_DB_CONNECTION or the Api user-secrets to run this test."),
        connection =>
        {
            using var db = new AuthDbContext(
                new DbContextOptionsBuilder<AuthDbContext>().UseSqlServer(connection).Options,
                new FixedTenant(Guid.Empty)
            );
            db.Database.Migrate();
        }
    );

    private readonly WebApplicationFactory<Program> _factory;

    public UserTermsAcceptanceFlowTests(AuthApiFactory factory) =>
        _factory = factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("ConnectionStrings:Default", Database.ConnectionString);
            builder.ConfigureAppConfiguration(
                (_, config) =>
                    config.AddInMemoryCollection(
                        new Dictionary<string, string?>
                        {
                            ["Jwt:PrivateKeyPath"] = string.Empty,
                            ["Jwt:PrivateKeyPem"] = string.Empty,
                            ["Mfa:Enforced"] = "false",
                        }
                    )
            );
            // TestServer no trae IP de origen.
            builder.ConfigureTestServices(services => services.AddSingleton<IStartupFilter, ClientIpFilter>());
        });

    [Fact(Timeout = 180_000)]
    public async Task Pending_office_terms_do_not_block_a_portal_client_but_still_block_the_staff()
    {
        await ResetPersonalTermsAsync();
        var office = await SeedOfficeAsync(officeTermsAccepted: false);

        var client = await SignInAsync(office.Id, UserActorType.CustomerPortal);
        var staff = await SignInAsync(office.Id, UserActorType.TenantEmployee);

        Assert.Equal(HttpStatusCode.OK, (await GetAsync("/auth/me", client.Token)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await GetAsync("/auth/me", staff.Token)).StatusCode);
    }

    [Theory(Timeout = 180_000)]
    [InlineData(UserActorType.TenantEmployee, "StaffTerms")]
    [InlineData(UserActorType.CustomerPortal, "PortalTerms")]
    public async Task Each_user_accepts_their_own_text_and_the_proof_is_kept(UserActorType actor, string kind)
    {
        await ResetPersonalTermsAsync();
        var office = await SeedOfficeAsync(officeTermsAccepted: true);
        var versionId = await PublishAsync(kind, "2026-12-11");
        var user = await SignInAsync(office.Id, actor);

        var blocked = await GetAsync("/auth/me", user.Token);
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        Assert.Contains("Terms.PersonalNotAccepted", await blocked.Content.ReadAsStringAsync());
        var pending = await ReadAsync(await GetAsync("/auth/tenant/terms/mine", user.Token));
        Assert.False(pending.GetProperty("accepted").GetBoolean());
        Assert.Equal(versionId, pending.GetProperty("termsVersionId").GetGuid());

        // Lo que el cuerpo diga de IP o equipo se ignora.
        var accepted = await AcceptAsync(user.Token, versionId, new { ipAddress = "9.9.9.9", deviceName = "Forged" });

        Assert.True(accepted.IsSuccessStatusCode, await accepted.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.OK, (await GetAsync("/auth/me", user.Token)).StatusCode);
        var proof = Assert.Single(await ProofsAsync(user.Id));
        Assert.Equal(
            (office.Id, actor.ToString(), kind, versionId, "2026-12-11", Hash, "en-US"),
            (
                (Guid)proof["TenantId"]!,
                proof["ActorType"],
                proof["Kind"],
                (Guid)proof["TermsVersionId"]!,
                proof["TermsVersion"],
                proof["ContentHash"],
                proof["Locale"]
            )
        );
        Assert.Equal(
            (ClientIp, Browser, "Chrome on Windows"),
            (proof["IpAddress"], proof["UserAgent"], proof["DeviceName"])
        );
        Assert.Equal(user.SessionId, (Guid)proof["SessionId"]!);

        // La personal nunca cuenta por la oficina y aceptar otra vez no agrega otra prueba.
        Assert.Equal(1, await CountOfficeAcceptancesAsync(office.Id));
        Assert.True((await AcceptAsync(user.Token, versionId)).IsSuccessStatusCode);
        Assert.Single(await ProofsAsync(user.Id));
    }

    private async Task<Tenant> SeedOfficeAsync(bool officeTermsAccepted)
    {
        var tenant = Tenant
            .Register(Guid.NewGuid(), "Office", $"u{Guid.NewGuid():N}"[..20], TenantKind.Customer, "America/New_York")
            .Value;
        await using var db = NewContext(tenant.Id);
        db.Add(tenant);
        if (officeTermsAccepted)
        {
            var current = await db
                .TermsVersions.AsNoTracking()
                .Where(v => v.Kind == TermsKind.TermsOfService)
                .OrderByDescending(v => v.EffectiveFromUtc)
                .FirstAsync();
            db.TenantTermsAcceptances.Add(
                TenantTermsAcceptance.Accept(
                    tenant.Id,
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
        }
        await db.SaveChangesAsync();
        return tenant;
    }

    private sealed record SignedIn(Guid Id, Guid SessionId, string Token);

    private async Task<SignedIn> SignInAsync(Guid tenantId, UserActorType actor)
    {
        string hash;
        using (var scope = _factory.Services.CreateScope())
            hash = scope.ServiceProvider.GetRequiredService<IPasswordHasher>().Hash(Password);
        var email = $"{Guid.NewGuid():N}@example.test";
        var user = User.Register(
            tenantId,
            "Test",
            "Person",
            email,
            hash,
            actor,
            actor == UserActorType.CustomerPortal ? Guid.NewGuid() : null
        ).Value;
        await using (var db = NewContext(tenantId))
        {
            db.Users.Add(user);
            await db.SaveChangesAsync();
        }

        var session = await ReadAsync(
            await Client()
                .PostAsJsonAsync(
                    "/auth/login",
                    new
                    {
                        Email = email,
                        Password,
                        TenantId = tenantId,
                        AccountKind = actor == UserActorType.CustomerPortal ? "Portal" : "Staff",
                    }
                )
        );
        var token = (
            session.TryGetProperty("tokens", out var tokens) && tokens.ValueKind == JsonValueKind.Object
                ? tokens
                : session
        )
            .GetProperty("accessToken")
            .GetString()!;
        var sid = new System.IdentityModel.Tokens.Jwt.JwtSecurityTokenHandler()
            .ReadJwtToken(token)
            .Claims.First(claim => claim.Type == "sid")
            .Value;
        return new SignedIn(user.Id, Guid.Parse(sid), token);
    }

    private HttpClient Client()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", Browser);
        return client;
    }

    private Task<HttpResponseMessage> GetAsync(string path, string token)
    {
        var client = Client();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client.GetAsync(path);
    }

    private Task<HttpResponseMessage> AcceptAsync(string token, Guid versionId, object? extra = null)
    {
        var client = Client();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var body = new Dictionary<string, object?> { ["termsVersionId"] = versionId };
        foreach (var property in extra?.GetType().GetProperties() ?? [])
            body[property.Name] = property.GetValue(extra);
        return client.PostAsJsonAsync("/auth/tenant/terms/mine/accept", body);
    }

    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {text}");
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    private static async Task<Guid> PublishAsync(string kind, string version, bool requiresReacceptance = true)
    {
        var id = Guid.NewGuid();
        await ExecuteAsync(
            """
            INSERT INTO TermsVersions (Id, Kind, Version, ContentFileId, ContentHash, EffectiveFromUtc, Locale, CreatedAtUtc, CreatedByUserId, RequiresReacceptance)
            VALUES (@id, @kind, @version, NEWID(), @hash, SYSUTCDATETIME(), 'en-US', SYSUTCDATETIME(), NEWID(), @required)
            """,
            ("@id", id),
            ("@kind", kind),
            ("@version", version),
            ("@hash", Hash),
            ("@required", requiresReacceptance)
        );
        return id;
    }

    private static Task ResetPersonalTermsAsync() =>
        ExecuteAsync("DELETE FROM TermsVersions WHERE Kind IN ('StaffTerms', 'PortalTerms')");

    private static async Task ExecuteAsync(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new SqlConnection(Database.ConnectionString);
        await connection.OpenAsync();
        await using var command = new SqlCommand(sql, connection);
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<List<Dictionary<string, object?>>> ProofsAsync(Guid userId)
    {
        await using var connection = new SqlConnection(Database.ConnectionString);
        await connection.OpenAsync();
        await using var command = new SqlCommand("SELECT * FROM UserTermsAcceptances WHERE UserId = @user", connection);
        command.Parameters.AddWithValue("@user", userId);
        await using var reader = await command.ExecuteReaderAsync();
        var rows = new List<Dictionary<string, object?>>();
        while (await reader.ReadAsync())
            rows.Add(
                Enumerable
                    .Range(0, reader.FieldCount)
                    .ToDictionary(reader.GetName, i => reader.IsDBNull(i) ? null : reader.GetValue(i))
            );
        return rows;
    }

    private static async Task<int> CountOfficeAcceptancesAsync(Guid tenantId)
    {
        await using var db = NewContext(tenantId);
        return await db.TenantTermsAcceptances.CountAsync();
    }

    private static AuthDbContext NewContext(Guid tenantId) =>
        new(
            new DbContextOptionsBuilder<AuthDbContext>().UseSqlServer(Database.ConnectionString).Options,
            new FixedTenant(tenantId)
        );

    private sealed class ClientIpFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) =>
            app =>
            {
                app.Use(
                    (context, following) =>
                    {
                        context.Connection.RemoteIpAddress = IPAddress.Parse(ClientIp);
                        return following(context);
                    }
                );
                next(app);
            };
    }

    private sealed class FixedTenant(Guid tenantId) : ITenantContext
    {
        public Guid TenantId => tenantId;
        public bool HasTenant => tenantId != Guid.Empty;

        public void SetTenant(Guid id) { }
    }
}
