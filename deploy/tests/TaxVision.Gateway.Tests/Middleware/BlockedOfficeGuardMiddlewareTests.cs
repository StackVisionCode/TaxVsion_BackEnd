using System.Security.Claims;
using BuildingBlocks.ActorTypeAuthorization;
using Microsoft.AspNetCore.Http;
using TaxVision.Gateway.Middleware;
using Xunit;

namespace TaxVision.Gateway.Tests.Middleware;

/// <summary>
/// El administrador de una oficina bloqueada por no pagar solo usa la pantalla de bloqueo, aunque escriba otra
/// direcci�n a mano; las descargas se abren con la liberaci�n.
/// </summary>
public sealed class BlockedOfficeGuardMiddlewareTests
{
    [Theory]
    [InlineData("GET", "/customers")]
    [InlineData("GET", "/dashboard/summary")]
    [InlineData("POST", "/tasks")]
    [InlineData("GET", "/storage/files")]
    [InlineData("POST", "/customers/export")]
    [InlineData("POST", "/communication/exports/conversations")]
    [InlineData("PUT", "/auth/me")]
    [InlineData("GET", "/auth/users")]
    public async Task Everything_else_is_closed(string method, string path)
    {
        var (status, passed, body) = await SendAsync(method, path, Blocked());

        Assert.False(passed);
        Assert.Equal(StatusCodes.Status403Forbidden, status);
        Assert.Contains("Auth.SubscriptionInactive", body);
    }

    [Theory]
    [InlineData("GET", "/auth/me")]
    [InlineData("GET", "/auth/me/access")]
    [InlineData("POST", "/auth/refresh")]
    [InlineData("POST", "/auth/logout")]
    [InlineData("GET", "/subscriptions/me")]
    [InlineData("POST", "/auth/account/handoff")]
    [InlineData("GET", "/auth/tenant/terms/status")]
    [InlineData("POST", "/auth/tenant/export-request")]
    [InlineData("GET", "/tenants/branding/public/acme")]
    public async Task The_blocked_screen_keeps_working(string method, string path) =>
        Assert.True((await SendAsync(method, path, Blocked())).Passed);

    [Fact]
    public async Task The_release_opens_the_downloads_and_nothing_more()
    {
        var released = Blocked(
            new Claim(ClosedTenantExportAccess.BlockedOfficeClaimType, ClosedTenantExportAccess.BlockedOffice)
        );

        Assert.True((await SendAsync("POST", "/customers/export", released)).Passed);
        Assert.True((await SendAsync("POST", "/storage/exports/office-files", released)).Passed);
        Assert.False((await SendAsync("GET", "/customers", released)).Passed);
    }

    [Fact]
    public async Task Sessions_without_the_mark_are_not_affected()
    {
        var normal = User("TenantAdmin");

        Assert.True((await SendAsync("GET", "/customers", normal)).Passed);
        Assert.True((await SendAsync("GET", "/customers", new ClaimsPrincipal(new ClaimsIdentity()))).Passed);
    }

    private static ClaimsPrincipal Blocked(params Claim[] more) =>
        User("TenantAdmin", [new Claim(BlockedOfficeAccess.ClaimType, BlockedOfficeAccess.BillingBlocked), .. more]);

    private static ClaimsPrincipal User(string actor, params Claim[] claims) =>
        new(new ClaimsIdentity([new Claim("actor_type", actor), .. claims], "Bearer"));

    private static async Task<(int Status, bool Passed, string Body)> SendAsync(
        string method,
        string path,
        ClaimsPrincipal user
    )
    {
        var passed = false;
        var middleware = new BlockedOfficeGuardMiddleware(_ =>
        {
            passed = true;
            return Task.CompletedTask;
        });
        var context = new DefaultHttpContext { User = user };
        context.Request.Method = method;
        context.Request.Path = path;
        context.Response.Body = new MemoryStream();

        await middleware.InvokeAsync(context);
        context.Response.Body.Position = 0;
        return (context.Response.StatusCode, passed, await new StreamReader(context.Response.Body).ReadToEndAsync());
    }
}
