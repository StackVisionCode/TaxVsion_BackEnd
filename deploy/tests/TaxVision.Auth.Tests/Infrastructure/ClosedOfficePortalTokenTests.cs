using System.IdentityModel.Tokens.Jwt;
using BuildingBlocks.ActorTypeAuthorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Options;
using TaxVision.Auth.Domain.Users;
using TaxVision.Auth.Infrastructure.Security;

namespace TaxVision.Auth.Tests.Infrastructure;

/// <summary>
/// CP-09 (D-91): el token acotado de una oficina cerrada es de solo descarga para el cliente del portal y de solo
/// exportación para el TenantAdmin. Nunca los dos.
/// </summary>
public sealed class ClosedOfficePortalTokenTests
{
    private static readonly User Client = User.Register(
        Guid.NewGuid(),
        "Cleo",
        "Client",
        "cleo@example.com",
        "hash",
        UserActorType.CustomerPortal,
        Guid.NewGuid()
    ).Value;

    private static readonly User Admin = User.Register(
        Guid.NewGuid(),
        "Ada",
        "Admin",
        "ada@example.com",
        "hash",
        UserActorType.TenantAdmin
    ).Value;

    [Fact]
    public void A_portal_client_of_a_closed_office_gets_the_download_only_mark()
    {
        var token = Read(
            Generator().Generate(Client, "UTC", Guid.NewGuid(), [], ["pwd"], tenantExportOnly: true).Token
        );

        Assert.Contains(
            token.Claims,
            claim =>
                claim.Type == ClosedOfficePortalAccess.ClaimType && claim.Value == ClosedOfficePortalAccess.DownloadOnly
        );
        Assert.DoesNotContain(token.Claims, claim => claim.Type == ClosedTenantExportAccess.ClaimType);
    }

    [Fact]
    public void The_tenant_admin_keeps_the_export_only_mark()
    {
        var token = Read(Generator().Generate(Admin, "UTC", Guid.NewGuid(), [], ["pwd"], tenantExportOnly: true).Token);

        Assert.Contains(token.Claims, claim => claim.Type == ClosedTenantExportAccess.ClaimType);
        Assert.DoesNotContain(token.Claims, claim => claim.Type == ClosedOfficePortalAccess.ClaimType);
    }

    [Fact]
    public void A_normal_portal_session_has_no_mark()
    {
        var token = Read(Generator().Generate(Client, "UTC", Guid.NewGuid(), [], ["pwd"]).Token);

        Assert.DoesNotContain(token.Claims, claim => claim.Type == ClosedOfficePortalAccess.ClaimType);
    }

    private static JwtTokenGenerator Generator()
    {
        var options = Options.Create(
            new JwtOptions
            {
                Issuer = "TaxVision.Auth",
                Audience = "TaxVision.Services",
                Secret = "a-test-secret-that-is-long-enough-for-hs256",
            }
        );
        return new JwtTokenGenerator(options, new SigningKeyProvider(options, new TestHostEnvironment()));
    }

    private static JwtSecurityToken Read(string token) => new JwtSecurityTokenHandler().ReadJwtToken(token);

    private sealed class TestHostEnvironment : IWebHostEnvironment
    {
        public string WebRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
        public string ApplicationName { get; set; } = "TaxVision.Auth.Tests";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public string EnvironmentName { get; set; } = "Testing";
    }
}
