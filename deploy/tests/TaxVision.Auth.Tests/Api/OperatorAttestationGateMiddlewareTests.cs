using System.Security.Claims;
using BuildingBlocks.ActorTypeAuthorization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using TaxVision.Auth.Api.Middleware;

namespace TaxVision.Auth.Tests.Api;

/// <summary>El token «solo aviso» (DV2-22) solo lee el texto, firma y cierra sesión; lo demás responde 403.</summary>
public sealed class OperatorAttestationGateMiddlewareTests
{
    private static async Task<(int Status, bool Passed, string Body)> SendAsync(
        string method,
        string path,
        bool attestationOnly,
        bool anonymousEndpoint = false
    )
    {
        var passed = false;
        var middleware = new OperatorAttestationGateMiddleware(_ =>
        {
            passed = true;
            return Task.CompletedTask;
        });
        var context = new DefaultHttpContext();
        context.Request.Method = method;
        context.Request.Path = path;
        context.Response.Body = new MemoryStream();
        var claims = new List<Claim> { new("sub", Guid.NewGuid().ToString()) };
        if (attestationOnly)
            claims.Add(new Claim(OperatorAttestationToken.ClaimType, OperatorAttestationToken.Required));
        context.User = new ClaimsPrincipal(new ClaimsIdentity(claims, "Bearer"));
        if (anonymousEndpoint)
            context.SetEndpoint(
                new Endpoint(null, new EndpointMetadataCollection(new AllowAnonymousAttribute()), "anon")
            );

        await middleware.InvokeAsync(context);
        context.Response.Body.Position = 0;
        return (context.Response.StatusCode, passed, await new StreamReader(context.Response.Body).ReadToEndAsync());
    }

    [Theory]
    [InlineData("GET", "/auth/platform/attestations/current")]
    [InlineData("POST", "/auth/platform/attestations/current/sign")]
    [InlineData("POST", "/auth/logout")]
    public async Task The_notice_token_reaches_only_the_notice_and_logout(string method, string path)
    {
        var (_, passed, _) = await SendAsync(method, path, attestationOnly: true);

        Assert.True(passed);
    }

    [Theory]
    [InlineData("GET", "/auth/me")]
    [InlineData("POST", "/auth/reauthenticate")]
    [InlineData("GET", "/auth/platform/attestations")]
    [InlineData("POST", "/auth/platform/attestations/notices")]
    [InlineData("GET", "/auth/platform/operators")]
    public async Task Anything_else_is_forbidden_with_the_notice_token(string method, string path)
    {
        var (status, passed, body) = await SendAsync(method, path, attestationOnly: true);

        Assert.False(passed);
        Assert.Equal(StatusCodes.Status403Forbidden, status);
        Assert.Contains(OperatorAttestationToken.ErrorCode, body);
    }

    [Fact]
    public async Task Anonymous_endpoints_like_refresh_keep_working()
    {
        var (_, passed, _) = await SendAsync("POST", "/auth/refresh", attestationOnly: true, anonymousEndpoint: true);

        Assert.True(passed);
    }

    [Fact]
    public async Task A_full_session_is_not_affected()
    {
        var (_, passed, _) = await SendAsync("GET", "/auth/me", attestationOnly: false);

        Assert.True(passed);
    }
}
