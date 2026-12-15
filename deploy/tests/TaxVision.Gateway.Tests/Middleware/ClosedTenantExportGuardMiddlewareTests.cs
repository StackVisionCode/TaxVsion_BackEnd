using System.Security.Claims;
using BuildingBlocks.ActorTypeAuthorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using TaxVision.Gateway.Middleware;
using Xunit;

namespace TaxVision.Gateway.Tests.Middleware;

/// <summary>Primera barrera del acceso de solo exportación (V2-F5-L12): fuera de la lista cerrada, 403.</summary>
public sealed class ClosedTenantExportGuardMiddlewareTests
{
    private const string FileId = "3f2504e0-4f89-11d3-9a0c-0305e82c3301";

    private static async Task<(int Status, bool Passed, string Body)> SendAsync(
        string method,
        string path,
        bool exportOnly,
        bool enabled = true,
        bool released = true
    )
    {
        var passed = false;
        var middleware = new ClosedTenantExportGuardMiddleware(
            _ =>
            {
                passed = true;
                return Task.CompletedTask;
            },
            Options.Create(new ClosedTenantExportGuardOptions { Enabled = enabled })
        );
        var context = new DefaultHttpContext();
        context.Request.Method = method;
        context.Request.Path = path;
        context.Response.Body = new MemoryStream();
        var claims = new List<Claim> { new("actor_type", "TenantAdmin") };
        if (exportOnly)
            claims.Add(new Claim(ClosedTenantExportAccess.ClaimType, ClosedTenantExportAccess.ExportOnly));
        if (exportOnly && released)
            claims.Add(new Claim(ClosedTenantExportAccess.ReleaseClaimType, ClosedTenantExportAccess.Released));
        context.User = new ClaimsPrincipal(new ClaimsIdentity(claims, "Bearer"));

        await middleware.InvokeAsync(context);
        context.Response.Body.Position = 0;
        return (context.Response.StatusCode, passed, await new StreamReader(context.Response.Body).ReadToEndAsync());
    }

    [Theory]
    [InlineData("GET", "/customers")]
    [InlineData("GET", "/storage/files")]
    [InlineData("POST", "/tasks")]
    [InlineData("GET", "/auth/me/access")]
    [InlineData("POST", "/billing/invoices")]
    public async Task Blocks_non_export_routes(string method, string path)
    {
        var (status, passed, body) = await SendAsync(method, path, exportOnly: true);

        Assert.False(passed);
        Assert.Equal(StatusCodes.Status403Forbidden, status);
        Assert.Contains(ClosedTenantExportAccess.ErrorCode, body);
    }

    [Theory]
    [InlineData("POST", "/storage/files/zip")]
    [InlineData("POST", "/storage/files/" + FileId + "/download-url")]
    [InlineData("GET", "/tasks/forms/reports/export")]
    [InlineData("POST", "/customers/export")]
    [InlineData("POST", "/signature/exports/signed-documents")]
    [InlineData("POST", "/storage/exports/office-files")]
    [InlineData("POST", "/billing/exports/invoices")]
    [InlineData("POST", "/communication/exports/conversations")]
    [InlineData("POST", "/sms/exports/messages")]
    [InlineData("POST", "/calendar/exports/appointments")]
    [InlineData("POST", "/notes/exports/notes")]
    [InlineData("POST", "/financial/exports/movements")]
    [InlineData("GET", "/auth/me")]
    [InlineData("POST", "/auth/logout")]
    [InlineData("POST", "/auth/refresh")]
    public async Task Lets_the_inventory_through(string method, string path)
    {
        var (_, passed, _) = await SendAsync(method, path, exportOnly: true);

        Assert.True(passed);
    }

    [Theory]
    [InlineData("POST", "/storage/files/zip", false)]
    [InlineData("POST", "/customers/export", false)]
    [InlineData("GET", "/auth/me", true)]
    [InlineData("GET", "/auth/tenant/export-request", true)]
    [InlineData("POST", "/auth/tenant/export-request", true)]
    public async Task Without_the_release_it_only_asks_for_the_export(string method, string path, bool expected)
    {
        var (status, passed, body) = await SendAsync(method, path, exportOnly: true, released: false);

        Assert.Equal(expected, passed);
        if (expected)
            return;
        Assert.Equal(StatusCodes.Status403Forbidden, status);
        Assert.Contains(ClosedTenantExportAccess.ReleaseRequiredCode, body);
    }

    [Fact]
    public async Task With_the_flag_off_the_mark_opens_nothing()
    {
        var (status, passed, body) = await SendAsync("POST", "/storage/files/zip", exportOnly: true, enabled: false);

        Assert.False(passed);
        Assert.Equal(StatusCodes.Status403Forbidden, status);
        Assert.Contains(ClosedTenantExportAccess.ErrorCode, body);
    }

    [Fact]
    public async Task A_full_session_is_not_affected()
    {
        var (_, passed, _) = await SendAsync("GET", "/customers", exportOnly: false, enabled: false);

        Assert.True(passed);
    }
}
