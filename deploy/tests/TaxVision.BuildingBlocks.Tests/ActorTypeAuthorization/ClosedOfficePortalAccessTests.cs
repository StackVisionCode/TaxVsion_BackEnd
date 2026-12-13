using System.Security.Claims;
using BuildingBlocks.ActorTypeAuthorization;
using Xunit;

namespace TaxVision.BuildingBlocks.Tests.ActorTypeAuthorization;

/// <summary>CP-09 (D-91): el cliente del portal de una oficina cerrada solo lista y descarga lo suyo.</summary>
public sealed class ClosedOfficePortalAccessTests
{
    private const string FileId = "3f2504e0-4f89-11d3-9a0c-0305e82c3301";

    [Fact]
    public void Allowed_routes_are_the_closed_list()
    {
        (string Method, string Path)[] inventory =
        [
            ("GET", "/storage/files"),
            ("POST", "/storage/files/{fileId}/download-url"),
            ("POST", "/storage/files/zip"),
            ("GET", "/billing/portal/invoices"),
            ("GET", "/auth/me"),
            ("GET", "/auth/session-policy"),
            ("POST", "/auth/logout"),
        ];

        Assert.Equal(inventory, ClosedOfficePortalAccess.AllowedRoutes);
        Assert.Equal("portal_access", ClosedOfficePortalAccess.ClaimType);
        Assert.Equal("download_only", ClosedOfficePortalAccess.DownloadOnly);
        Assert.Equal("Tenant.PortalDownloadOnly", ClosedOfficePortalAccess.ErrorCode);
    }

    [Theory]
    [InlineData("GET", "/storage/files")]
    [InlineData("get", "/storage/files/")]
    [InlineData("POST", "/storage/files/" + FileId + "/download-url")]
    [InlineData("POST", "/storage/files/zip")]
    [InlineData("GET", "/auth/me")]
    [InlineData("POST", "/auth/logout")]
    public void Download_paths_are_allowed(string method, string path) =>
        Assert.True(ClosedOfficePortalAccess.IsAllowed(method, path));

    [Theory]
    [InlineData("DELETE", "/storage/files/" + FileId)]
    [InlineData("POST", "/storage/files/uploads")]
    [InlineData("GET", "/storage/files/summary")]
    [InlineData("POST", "/storage/files//download-url")]
    [InlineData("POST", "/storage/exports/office-files")]
    [InlineData("GET", "/billing/invoices")]
    [InlineData("GET", "/communication/conversations")]
    [InlineData("POST", "/payments/checkout")]
    [InlineData("GET", "/auth/me/access")]
    public void Other_paths_are_not_allowed(string method, string path) =>
        Assert.False(ClosedOfficePortalAccess.IsAllowed(method, path));

    [Fact]
    public void Only_a_marked_portal_client_is_download_only()
    {
        Assert.True(ClosedOfficePortalAccess.IsDownloadOnly(Principal("CustomerPortal", marked: true)));
        Assert.False(ClosedOfficePortalAccess.IsDownloadOnly(Principal("CustomerPortal", marked: false)));
        // La marca en otro actor no abre nada, pero igual lo acota.
        Assert.False(ClosedOfficePortalAccess.IsDownloadOnly(Principal("TenantAdmin", marked: true)));
        Assert.True(ClosedOfficePortalAccess.HasMark(Principal("TenantAdmin", marked: true)));
        Assert.False(ClosedOfficePortalAccess.HasMark(Principal("CustomerPortal", marked: false)));
    }

    private static ClaimsPrincipal Principal(string actorType, bool marked)
    {
        var claims = new List<Claim> { new("actor_type", actorType) };
        if (marked)
            claims.Add(new Claim(ClosedOfficePortalAccess.ClaimType, ClosedOfficePortalAccess.DownloadOnly));
        return new ClaimsPrincipal(new ClaimsIdentity(claims, "Bearer"));
    }
}
