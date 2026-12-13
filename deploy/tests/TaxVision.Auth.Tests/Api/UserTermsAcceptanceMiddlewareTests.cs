using System.Security.Claims;
using BuildingBlocks.ActorTypeAuthorization;
using Microsoft.AspNetCore.Http;
using TaxVision.Auth.Api.Middleware;
using TaxVision.Auth.Domain.Terms;
using TaxVision.Auth.Domain.Users;
using TaxVision.Auth.Tests.Application;

namespace TaxVision.Auth.Tests.Api;

/// <summary>F0-18: 409 a la persona que no aceptó su propio texto; exentos por el token firmado, nunca por la petición.</summary>
public sealed class UserTermsAcceptanceMiddlewareTests
{
    private readonly Guid _tenantId = Guid.NewGuid();
    private readonly Guid _userId = Guid.NewGuid();
    private readonly InMemoryUserTermsAcceptances _acceptances = new();
    private readonly InMemoryTermsVersions _versions = new();

    [Theory]
    [InlineData("TenantEmployee", TermsKind.StaffTerms)]
    [InlineData("TenantAdmin", TermsKind.StaffTerms)]
    [InlineData("CustomerPortal", TermsKind.PortalTerms)]
    public async Task Whoever_has_their_text_pending_is_blocked_until_accepting_it(string actor, TermsKind kind)
    {
        var version = _versions.Seed(kind, "v-1");

        Assert.Equal(StatusCodes.Status409Conflict, await InvokeAsync(actor));

        _acceptances.Seed(_tenantId, _userId, Enum.Parse<UserActorType>(actor), version);
        Assert.Equal(StatusCodes.Status200OK, await InvokeAsync(actor));
    }

    [Theory]
    [InlineData("TenantEmployee")]
    [InlineData("CustomerPortal")]
    public async Task Without_a_published_text_nobody_is_blocked(string actor) =>
        Assert.Equal(StatusCodes.Status200OK, await InvokeAsync(actor));

    [Theory]
    [InlineData("CustomerPortal", "session_surface", "mobile")]
    [InlineData("TenantEmployee", "session_surface", "crm_mobile")]
    [InlineData("TenantAdmin", "session_surface", "account")]
    [InlineData("PlatformAdmin", "session_surface", "platform_console")]
    [InlineData("Service", "client_id", "some-worker")]
    public async Task Apps_the_landing_account_operators_and_services_are_exempt(
        string actor,
        string claim,
        string value
    )
    {
        Publish();

        Assert.Equal(StatusCodes.Status200OK, await InvokeAsync(actor, extra: new Claim(claim, value)));
    }

    [Fact]
    public async Task What_the_request_says_about_itself_does_not_exempt_anyone()
    {
        Publish();

        Assert.Equal(
            StatusCodes.Status409Conflict,
            await InvokeAsync(
                "CustomerPortal",
                configure: context =>
                {
                    context.Request.Headers["X-Session-Surface"] = "mobile";
                    context.Request.Headers["X-Client-App"] = "client_mobile";
                    context.Request.QueryString = new QueryString("?session_surface=mobile");
                }
            )
        );
    }

    [Theory]
    [InlineData("/auth/tenant/terms/mine")]
    [InlineData("/auth/tenant/terms/mine/accept")]
    [InlineData("/auth/logout")]
    public async Task The_way_out_stays_open(string path)
    {
        Publish();

        Assert.Equal(
            StatusCodes.Status200OK,
            await InvokeAsync("TenantEmployee", configure: context => context.Request.Path = path)
        );
    }

    // Sin esto, el token de cambio de contraseña quedaría entre el 409 de los términos y el 403 de su propia lista.
    [Theory]
    [InlineData("/auth/password/change", StatusCodes.Status200OK)]
    [InlineData("/auth/users", StatusCodes.Status409Conflict)]
    public async Task A_pending_password_change_goes_before_the_terms(string path, int status)
    {
        Publish();

        Assert.Equal(
            status,
            await InvokeAsync(
                "CustomerPortal",
                new Claim(PasswordChangeToken.ClaimType, PasswordChangeToken.Required),
                context =>
                {
                    context.Request.Method = "POST";
                    context.Request.Path = path;
                }
            )
        );
    }

    private void Publish()
    {
        _versions.Seed(TermsKind.StaffTerms, "s-1");
        _versions.Seed(TermsKind.PortalTerms, "p-1");
    }

    private async Task<int> InvokeAsync(string actor, Claim? extra = null, Action<HttpContext>? configure = null)
    {
        var claims = new List<Claim>
        {
            new("tenant_id", _tenantId.ToString()),
            new("sub", _userId.ToString()),
            new(ClaimNames.ActorType, actor),
        };
        if (extra is not null)
            claims.Add(extra);
        var context = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(claims, "Test")),
            Response = { Body = new MemoryStream() },
        };
        context.Request.Path = "/auth/users";
        configure?.Invoke(context);

        await new UserTermsAcceptanceMiddleware(_ => Task.CompletedTask).InvokeAsync(
            context,
            _versions.Reader(_acceptances)
        );
        return context.Response.StatusCode;
    }
}
