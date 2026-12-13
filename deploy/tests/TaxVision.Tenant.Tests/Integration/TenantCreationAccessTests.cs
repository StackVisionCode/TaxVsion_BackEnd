using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Xunit;

namespace TaxVision.Tenant.Tests.Integration;

/// <summary>
/// PW-02: nadie fuera de TaxOffix crea una oficina con prueba gratis. <c>POST /tenants</c> es solo del operador con
/// <c>platform.tenants.create</c>; el alta pública pasa por el registro pagado (<c>internal/tenants/from-onboarding</c>).
/// </summary>
public sealed class TenantCreationAccessTests(TenantApiFactory factory) : IClassFixture<TenantApiFactory>
{
    private static readonly object Body = new
    {
        Name = "Free Trial Office",
        Subdomain = $"free{Guid.NewGuid():N}"[..20],
        AdminEmail = "owner@example.test",
    };

    [Fact]
    public async Task Anonymous_caller_cannot_create_an_office()
    {
        var response = await factory.CreateClient().PostAsJsonAsync("/tenants", Body);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Theory]
    [InlineData("TenantAdmin")]
    [InlineData("TenantEmployee")]
    [InlineData("CustomerPortal")]
    public async Task Office_users_cannot_create_an_office(string actorType)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            JwtTestTokenFactory.MintActor(factory, Guid.NewGuid(), Guid.NewGuid(), actorType)
        );

        var response = await client.PostAsJsonAsync("/tenants", Body);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Provisioning_from_onboarding_rejects_user_tokens()
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            JwtTestTokenFactory.MintActor(factory, Guid.NewGuid(), Guid.NewGuid(), "TenantAdmin")
        );

        var response = await client.PostAsJsonAsync(
            "/internal/tenants/from-onboarding",
            new
            {
                OnboardingId = Guid.NewGuid(),
                OfficeName = "Free",
                Subdomain = "free",
                AdminEmail = "a@example.test",
                PaymentCompletedAtUtc = DateTime.UtcNow,
            }
        );

        Assert.Contains(response.StatusCode, new[] { HttpStatusCode.Forbidden, HttpStatusCode.Unauthorized });
    }
}
