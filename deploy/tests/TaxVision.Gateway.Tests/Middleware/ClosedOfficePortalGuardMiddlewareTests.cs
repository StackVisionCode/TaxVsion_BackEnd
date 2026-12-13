using System.Security.Claims;
using BuildingBlocks.ActorTypeAuthorization;
using Microsoft.AspNetCore.Http;
using TaxVision.Gateway.Middleware;
using Xunit;

namespace TaxVision.Gateway.Tests.Middleware;

/// <summary>CP-09 (D-91): primera barrera del token de solo descarga del portal; fuera de la lista cerrada, 403.</summary>
public sealed class ClosedOfficePortalGuardMiddlewareTests
{
    private const string FileId = "3f2504e0-4f89-11d3-9a0c-0305e82c3301";

    private static async Task<(int Status, bool Passed, string Body)> SendAsync(
        string method,
        string path,
        bool downloadOnly
    )
    {
        var passed = false;
        var middleware = new ClosedOfficePortalGuardMiddleware(_ =>
        {
            passed = true;
            return Task.CompletedTask;
        });
        var context = new DefaultHttpContext();
        context.Request.Method = method;
        context.Request.Path = path;
        context.Response.Body = new MemoryStream();
        var claims = new List<Claim> { new("actor_type", "CustomerPortal") };
        if (downloadOnly)
            claims.Add(new Claim(ClosedOfficePortalAccess.ClaimType, ClosedOfficePortalAccess.DownloadOnly));
        context.User = new ClaimsPrincipal(new ClaimsIdentity(claims, "Bearer"));

        await middleware.InvokeAsync(context);
        context.Response.Body.Position = 0;
        return (context.Response.StatusCode, passed, await new StreamReader(context.Response.Body).ReadToEndAsync());
    }

    [Theory]
    [InlineData("GET", "/communication/conversations")]
    [InlineData("POST", "/storage/files/uploads")]
    [InlineData("POST", "/payments/checkout")]
    [InlineData("GET", "/calendar/appointments")]
    [InlineData("POST", "/storage/exports/office-files")]
    [InlineData("GET", "/auth/sessions/me")]
    public async Task Blocks_everything_but_downloads(string method, string path)
    {
        var (status, passed, body) = await SendAsync(method, path, downloadOnly: true);

        Assert.False(passed);
        Assert.Equal(StatusCodes.Status403Forbidden, status);
        Assert.Contains(ClosedOfficePortalAccess.ErrorCode, body);
    }

    [Theory]
    [InlineData("GET", "/storage/files")]
    [InlineData("POST", "/storage/files/" + FileId + "/download-url")]
    [InlineData("POST", "/storage/files/zip")]
    [InlineData("GET", "/auth/me")]
    [InlineData("POST", "/auth/logout")]
    [InlineData("POST", "/auth/refresh")]
    public async Task Lets_the_downloads_through(string method, string path)
    {
        var (_, passed, _) = await SendAsync(method, path, downloadOnly: true);

        Assert.True(passed);
    }

    [Fact]
    public async Task A_full_session_is_not_affected()
    {
        var (_, passed, _) = await SendAsync("GET", "/communication/conversations", downloadOnly: false);

        Assert.True(passed);
    }

    [Fact]
    public void Program_runs_the_guard() =>
        Assert.Contains(
            "UseMiddleware<ClosedOfficePortalGuardMiddleware>()",
            File.ReadAllText(RepoFile("src", "Gateway", "TaxVision.Gateway", "Program.cs")),
            StringComparison.Ordinal
        );

    private static string RepoFile(params string[] parts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "TaxVision.slnx")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return Path.Combine([dir!.FullName, .. parts]);
    }
}
