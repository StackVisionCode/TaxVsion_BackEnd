using System.Security.Claims;
using BuildingBlocks.ActorTypeAuthorization;
using Microsoft.AspNetCore.Http;
using TaxVision.Gateway.Middleware;
using Xunit;

namespace TaxVision.Gateway.Tests.Middleware;

/// <summary>Segunda capa: el token «solo aviso» del operador no sale de <c>/auth/</c> por el gateway.</summary>
public sealed class OperatorAttestationGuardMiddlewareTests
{
    private static async Task<(int Status, bool Passed, string Body)> SendAsync(string path, bool attestationOnly)
    {
        var passed = false;
        var middleware = new OperatorAttestationGuardMiddleware(_ =>
        {
            passed = true;
            return Task.CompletedTask;
        });
        var context = new DefaultHttpContext();
        context.Request.Path = path;
        context.Response.Body = new MemoryStream();
        var claims = new List<Claim>();
        if (attestationOnly)
            claims.Add(new Claim(OperatorAttestationToken.ClaimType, OperatorAttestationToken.Required));
        context.User = new ClaimsPrincipal(new ClaimsIdentity(claims, "Bearer"));

        await middleware.InvokeAsync(context);
        context.Response.Body.Position = 0;
        return (context.Response.StatusCode, passed, await new StreamReader(context.Response.Body).ReadToEndAsync());
    }

    [Theory]
    [InlineData("/customers")]
    [InlineData("/subscriptions/admin/plans")]
    [InlineData("/communication/support/tickets")]
    [InlineData("/authx/something")]
    public async Task Restricted_token_cannot_leave_auth(string path)
    {
        var (status, passed, body) = await SendAsync(path, attestationOnly: true);

        Assert.False(passed);
        Assert.Equal(StatusCodes.Status403Forbidden, status);
        Assert.Contains(OperatorAttestationToken.ErrorCode, body);
    }

    [Fact]
    public async Task Restricted_token_reaches_auth_which_decides_the_endpoint()
    {
        var (_, passed, _) = await SendAsync("/auth/platform/attestations/current", attestationOnly: true);

        Assert.True(passed);
    }

    [Fact]
    public async Task A_full_session_is_not_affected()
    {
        var (_, passed, _) = await SendAsync("/customers", attestationOnly: false);

        Assert.True(passed);
    }
}
