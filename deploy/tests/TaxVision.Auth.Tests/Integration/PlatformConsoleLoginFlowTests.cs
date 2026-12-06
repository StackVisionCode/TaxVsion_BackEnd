using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Tenancy;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Domain.Tenants;
using TaxVision.Auth.Domain.Users;
using TaxVision.Auth.Infrastructure.Persistence;

namespace TaxVision.Auth.Tests.Integration;

/// <summary>
/// V2-F4-L01 y L02 contra el host real de Auth (base temporal): el operador entra solo por la consola, enrola el
/// autenticador con el token de enrolamiento, renueva solo su cadena y cierra sesión. El login del CRM lo rechaza.
/// </summary>
public sealed class PlatformConsoleLoginFlowTests : IClassFixture<AuthApiFactory>
{
    private const string Password = "Console-Test-Password-1!";
    private readonly WebApplicationFactory<Program> _factory;
    private readonly string _email = $"op{Guid.NewGuid():N}"[..16] + "@example.test";

    public PlatformConsoleLoginFlowTests(AuthApiFactory factory) =>
        // Los tokens que emite el host se validan en el mismo host: se firman con el secreto de la fábrica.
        _factory = factory.WithWebHostBuilder(builder =>
            builder.ConfigureAppConfiguration(
                (_, config) =>
                    config.AddInMemoryCollection(
                        new Dictionary<string, string?>
                        {
                            ["Jwt:PrivateKeyPath"] = string.Empty,
                            ["Jwt:PrivateKeyPem"] = string.Empty,
                        }
                    )
            )
        );

    [Fact(Timeout = 120_000)]
    public async Task Operator_enrolls_refreshes_and_signs_out_on_the_console()
    {
        await SeedUserAsync(PlatformTenant.Id, UserActorType.PlatformAdmin);
        var client = _factory.CreateClient();

        var login = await ReadAsync(
            await client.PostAsJsonAsync(Route("login"), new { email = _email, password = Password })
        );
        Assert.True(login.GetProperty("mfaSetupRequired").GetBoolean());
        Assert.Equal(JsonValueKind.Null, login.GetProperty("tokens").ValueKind);
        var enrollmentToken = login.GetProperty("enrollmentToken").GetString()!;

        // Con el token de enrolamiento no se entra a nada más.
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await SendAsync(client, HttpMethod.Get, "/auth/me", enrollmentToken)).StatusCode
        );

        var setup = await ReadAsync(
            await SendAsync(client, HttpMethod.Post, Route("mfa/enroll"), enrollmentToken, new { code = (string?)null })
        );
        var secret = setup.GetProperty("secret").GetString()!;
        Assert.StartsWith("otpauth://totp/", setup.GetProperty("otpAuthUri").GetString());

        var enrolled = await SendAsync(
            client,
            HttpMethod.Post,
            Route("mfa/enroll"),
            enrollmentToken,
            new { code = Totp(secret) }
        );
        var confirmed = await ReadAsync(enrolled);
        var tokens = confirmed.GetProperty("tokens");
        var access = tokens.GetProperty("accessToken").GetString()!;
        // El refresh viaja solo en la cookie HttpOnly; el cuerpo no lo trae.
        Assert.True(string.IsNullOrEmpty(tokens.GetProperty("refreshToken").GetString()));
        var refresh = RefreshCookieOf(enrolled);
        Assert.Equal(10, confirmed.GetProperty("recoveryCodes").GetArrayLength());
        var recoveryCode = confirmed.GetProperty("recoveryCodes")[0].GetString()!;
        Assert.Equal(SessionSurfaceClaim.PlatformConsole, ClaimOf(access, SessionSurfaceClaim.Type));
        Assert.Null(ClaimOf(access, MfaEnrollmentToken.ClaimType));
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(client, HttpMethod.Get, "/auth/me", access)).StatusCode);

        // El step-up común conserva la superficie de la consola.
        var reauth = await ReadAsync(
            await SendAsync(
                client,
                HttpMethod.Post,
                "/auth/reauthenticate",
                access,
                // El código del enrolamiento ya se usó: el del paso siguiente (ventana ±1).
                new { password = Password, code = Totp(secret, stepOffset: 1) }
            )
        );
        Assert.Equal(
            SessionSurfaceClaim.PlatformConsole,
            ClaimOf(reauth.GetProperty("accessToken").GetString()!, SessionSurfaceClaim.Type)
        );

        // Refresh ligado a la superficie: la ruta del CRM no renueva la cadena de la consola.
        var crmRefresh = await client.PostAsJsonAsync("/auth/refresh", new { refreshToken = refresh });
        Assert.Equal(HttpStatusCode.Unauthorized, crmRefresh.StatusCode);
        var renewal = await client.PostAsJsonAsync(Route("refresh"), new { refreshToken = refresh });
        var renewed = await ReadAsync(renewal);
        var renewedAccess = renewed.GetProperty("accessToken").GetString()!;
        var renewedRefresh = RefreshCookieOf(renewal);
        Assert.Equal(SessionSurfaceClaim.PlatformConsole, ClaimOf(renewedAccess, SessionSurfaceClaim.Type));

        var logout = await SendAsync(client, HttpMethod.Post, Route("logout"), renewedAccess);
        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        var afterLogout = await client.PostAsJsonAsync(Route("refresh"), new { refreshToken = renewedRefresh });
        Assert.Equal(HttpStatusCode.Unauthorized, afterLogout.StatusCode);

        // Segundo login: ya enrolado, pide el código y lo completa con un código de recuperación.
        var second = await ReadAsync(
            await client.PostAsJsonAsync(Route("login"), new { email = _email, password = Password })
        );
        Assert.True(second.GetProperty("mfaRequired").GetBoolean());
        var verified = await ReadAsync(
            await client.PostAsJsonAsync(
                Route("mfa/verify"),
                new { loginTicket = second.GetProperty("loginTicket").GetString(), recoveryCode }
            )
        );
        var verifiedAccess = verified.GetProperty("tokens").GetProperty("accessToken").GetString()!;
        Assert.Equal(SessionSurfaceClaim.PlatformConsole, ClaimOf(verifiedAccess, SessionSurfaceClaim.Type));
    }

    // Nunca revelar si la cuenta existe: oficina y email desconocido reciben lo mismo.
    [Fact(Timeout = 120_000)]
    public async Task An_office_user_gets_the_same_answer_as_an_unknown_email()
    {
        var office = Tenant
            .Register(Guid.NewGuid(), "Office", $"t{Guid.NewGuid():N}", TenantKind.Customer, "America/New_York")
            .Value;
        await using (var db = NewContext(office.Id))
        {
            db.Add(office);
            await db.SaveChangesAsync();
        }
        await SeedUserAsync(office.Id, UserActorType.TenantAdmin);
        var client = _factory.CreateClient();

        var officeAnswer = await client.PostAsJsonAsync(Route("login"), new { email = _email, password = Password });
        var unknownAnswer = await client.PostAsJsonAsync(
            Route("login"),
            new { email = "nobody@example.test", password = Password }
        );

        Assert.Equal(HttpStatusCode.Unauthorized, officeAnswer.StatusCode);
        Assert.Equal(unknownAnswer.StatusCode, officeAnswer.StatusCode);
        Assert.Equal(await unknownAnswer.Content.ReadAsStringAsync(), await officeAnswer.Content.ReadAsStringAsync());
    }

    // V2-F4-L02 en Reject (appsettings.json): el login del CRM responde al operador como a una clave mala.
    [Fact(Timeout = 120_000)]
    public async Task The_workspace_login_refuses_the_operator_like_a_bad_password()
    {
        await SeedUserAsync(PlatformTenant.Id, UserActorType.PlatformAdmin);
        var client = _factory.CreateClient();

        var right = await client.PostAsJsonAsync(
            "/auth/login",
            new
            {
                email = _email,
                password = Password,
                tenantId = PlatformTenant.Id,
            }
        );
        var wrong = await client.PostAsJsonAsync(
            "/auth/login",
            new
            {
                email = _email,
                password = "Wrong-Password-1!",
                tenantId = PlatformTenant.Id,
            }
        );

        Assert.Equal(HttpStatusCode.Unauthorized, right.StatusCode);
        Assert.Equal(await wrong.Content.ReadAsStringAsync(), await right.Content.ReadAsStringAsync());
    }

    private static string Route(string action) => $"/auth/platform/console/{action}";

    private async Task SeedUserAsync(Guid tenantId, UserActorType actorType)
    {
        string hash;
        using (var scope = _factory.Services.CreateScope())
            hash = scope.ServiceProvider.GetRequiredService<IPasswordHasher>().Hash(Password);

        var user = User.Register(tenantId, "Olga", "Operator", _email, hash, actorType).Value;
        await using var db = NewContext(tenantId);
        db.Users.Add(user);
        await db.SaveChangesAsync();
    }

    private static async Task<HttpResponseMessage> SendAsync(
        HttpClient client,
        HttpMethod method,
        string path,
        string bearer,
        object? body = null
    )
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        if (body is not null)
            request.Content = JsonContent.Create(body);
        return await client.SendAsync(request);
    }

    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {text}");
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    // Valor de la cookie del refresh de la consola en la respuesta.
    private static string RefreshCookieOf(HttpResponseMessage response)
    {
        const string prefix = "__Host-taxoffix-console-refresh=";
        var cookie = response
            .Headers.GetValues("Set-Cookie")
            .Single(value => value.StartsWith(prefix, StringComparison.Ordinal));
        return Uri.UnescapeDataString(cookie[prefix.Length..].Split(';')[0]);
    }

    private static string? ClaimOf(string jwt, string type) =>
        new JwtSecurityTokenHandler().ReadJwtToken(jwt).Claims.FirstOrDefault(claim => claim.Type == type)?.Value;

    // RFC 6238: HMAC-SHA1, paso de 30 s, 6 dígitos (lo mismo que TotpService).
    private static string Totp(string base32Secret, int stepOffset = 0)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var bits = string.Concat(
            base32Secret.TrimEnd('=').Select(c => Convert.ToString(alphabet.IndexOf(c), 2).PadLeft(5, '0'))
        );
        var key = Enumerable
            .Range(0, bits.Length / 8)
            .Select(i => Convert.ToByte(bits.Substring(i * 8, 8), 2))
            .ToArray();
        var counter = BitConverter.GetBytes(DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 30 + stepOffset);
        if (BitConverter.IsLittleEndian)
            Array.Reverse(counter);
        var hash = HMACSHA1.HashData(key, counter);
        var offset = hash[^1] & 0x0F;
        var binary =
            ((hash[offset] & 0x7F) << 24) | (hash[offset + 1] << 16) | (hash[offset + 2] << 8) | hash[offset + 3];
        return (binary % 1_000_000).ToString("D6");
    }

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
