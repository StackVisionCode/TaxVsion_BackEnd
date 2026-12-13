using System.Security.Claims;
using BuildingBlocks.ActorTypeAuthorization;
using Microsoft.AspNetCore.Http;
using TaxVision.Auth.Api.Common;
using TaxVision.Auth.Api.Middleware;

namespace TaxVision.Auth.Tests.Api;

/// <summary>
/// CP-09: en una oficina cerrada, configurar el MFA exigido o cambiar la contraseña pendiente solo lo hacen su cliente
/// del portal y su administrador, con el token de ese paso. Para cualquier otro el host sigue inactivo.
/// </summary>
public sealed class ClosedOfficeStepsMiddlewareTests
{
    private static readonly Guid Office = Guid.NewGuid();

    [Theory]
    [InlineData("/auth/mfa/totp/setup", MfaEnrollmentToken.ClaimType, MfaEnrollmentToken.Pending)]
    [InlineData("/auth/mfa/totp/confirm", MfaEnrollmentToken.ClaimType, MfaEnrollmentToken.Pending)]
    [InlineData("/auth/password/change", PasswordChangeToken.ClaimType, PasswordChangeToken.Required)]
    public async Task The_client_and_the_admin_complete_the_pending_step(string path, string claim, string value)
    {
        Assert.True(await PassesAsync(path, User("CustomerPortal", Office, claim, value)));
        Assert.True(await PassesAsync(path, User("TenantAdmin", Office, claim, value)));
    }

    [Theory]
    [InlineData("/auth/mfa/totp/setup", PasswordChangeToken.ClaimType, PasswordChangeToken.Required)]
    [InlineData("/auth/password/change", MfaEnrollmentToken.ClaimType, MfaEnrollmentToken.Pending)]
    [InlineData("/auth/mfa/totp/setup", ClosedOfficePortalAccess.ClaimType, ClosedOfficePortalAccess.DownloadOnly)]
    [InlineData("/auth/password/change", ClosedOfficePortalAccess.ClaimType, ClosedOfficePortalAccess.DownloadOnly)]
    [InlineData("/auth/mfa/totp/setup", ClosedTenantExportAccess.ClaimType, ClosedTenantExportAccess.ExportOnly)]
    [InlineData("/auth/password/change", ClosedTenantExportAccess.ClaimType, ClosedTenantExportAccess.ExportOnly)]
    public async Task Another_token_does_not_open_the_step(string path, string claim, string value)
    {
        Assert.False(await PassesAsync(path, User("CustomerPortal", Office, claim, value)));
        Assert.False(await PassesAsync(path, User("TenantAdmin", Office, claim, value)));
    }

    [Theory]
    [InlineData("TenantEmployee")]
    [InlineData("PlatformAdmin")]
    [InlineData("Service")]
    public async Task Everyone_else_stays_out(string actor) =>
        Assert.False(
            await PassesAsync(
                "/auth/mfa/totp/setup",
                User(actor, Office, MfaEnrollmentToken.ClaimType, MfaEnrollmentToken.Pending)
            )
        );

    [Theory]
    [InlineData("CustomerPortal")]
    [InlineData("TenantAdmin")]
    public async Task Someone_of_another_office_stays_out(string actor) =>
        Assert.False(
            await PassesAsync(
                "/auth/mfa/totp/setup",
                User(actor, Guid.NewGuid(), MfaEnrollmentToken.ClaimType, MfaEnrollmentToken.Pending)
            )
        );

    [Fact]
    public async Task Without_a_session_it_stays_inactive() =>
        Assert.False(await PassesAsync("/auth/password/change", new ClaimsPrincipal(new ClaimsIdentity())));

    [Theory]
    [InlineData("/auth/refresh")]
    [InlineData("/auth/login")]
    public async Task The_other_routes_of_the_closed_office_are_untouched(string path) =>
        Assert.True(await PassesAsync(path, new ClaimsPrincipal(new ClaimsIdentity())));

    [Fact]
    public async Task An_active_office_is_untouched() =>
        Assert.True(
            await PassesAsync(
                "/auth/password/change",
                User("TenantEmployee", Office, "sub", Guid.NewGuid().ToString()),
                closed: false
            )
        );

    private static ClaimsPrincipal User(string actor, Guid tenantId, string claim, string value) =>
        new(
            new ClaimsIdentity(
                [
                    new Claim(ClaimNames.TenantId, tenantId.ToString()),
                    new Claim(ClaimNames.ActorType, actor),
                    new Claim(claim, value),
                ],
                "Test"
            )
        );

    private static async Task<bool> PassesAsync(string path, ClaimsPrincipal user, bool closed = true)
    {
        var passed = false;
        var tenant = new ResolvedTenantContext();
        if (closed)
            tenant.SetExportWindowTenant(Office);
        else
            tenant.SetResolvedTenant(Office);
        var context = new DefaultHttpContext { User = user };
        context.Request.Method = "POST";
        context.Request.Path = path;

        await new ClosedOfficeStepsMiddleware(_ =>
        {
            passed = true;
            return Task.CompletedTask;
        }).InvokeAsync(context, tenant);

        Assert.Equal(passed ? StatusCodes.Status200OK : StatusCodes.Status404NotFound, context.Response.StatusCode);
        return passed;
    }
}
