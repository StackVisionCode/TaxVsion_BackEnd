using System.Security.Claims;
using BuildingBlocks.ActorTypeAuthorization;
using Xunit;

namespace TaxVision.BuildingBlocks.Tests.ActorTypeAuthorization;

/// <summary>Lista cerrada del acceso de solo exportación (V2-F5-L12): el inventario del plan, más /auth/me y logout.</summary>
public sealed class ClosedTenantExportAccessTests
{
    [Fact]
    public void Allowed_routes_match_the_inventory()
    {
        (string Method, string Path)[] inventory =
        [
            ("POST", "/storage/files/zip"),
            ("POST", "/storage/files/{fileId}/download-url"),
            ("POST", "/storage/library/files/{fileId}/download-url"),
            ("POST", "/storage/exports/office-files"),
            ("GET", "/tasks/forms/reports/export"),
            ("GET", "/mobile/staff/customers/{customerId}/trips/export"),
            ("POST", "/correspondence/messages/{id}/attachments/{attachmentId}/download"),
            ("GET", "/correspondence/messages/{id}/attachments/{attachmentId}/download-url"),
            ("POST", "/notes/{id}/attachments/{fileId}/download-url"),
            ("POST", "/communication/conversations/{id}/attachments/{fileId}/download-url"),
            ("POST", "/customers/export"),
            ("POST", "/customers/export/full-tax-ids"),
            ("POST", "/signature/exports/signed-documents"),
            ("POST", "/billing/exports/invoices"),
            ("POST", "/communication/exports/conversations"),
            ("POST", "/sms/exports/messages"),
            ("POST", "/calendar/exports/appointments"),
            ("POST", "/notes/exports/notes"),
            ("POST", "/financial/exports/movements"),
            ("GET", "/auth/me"),
            ("POST", "/auth/reauthenticate"),
            ("POST", "/auth/logout"),
            ("GET", "/auth/tenant/export-request"),
            ("POST", "/auth/tenant/export-request"),
        ];

        Assert.Equal(inventory, ClosedTenantExportAccess.AllowedRoutes);
        Assert.Equal("Tenant.ExportOnly", ClosedTenantExportAccess.ErrorCode);
        Assert.Equal("tenant_access", ClosedTenantExportAccess.ClaimType);
        Assert.Equal("export_only", ClosedTenantExportAccess.ExportOnly);
    }

    [Theory]
    [InlineData("POST", "/storage/files/zip")]
    [InlineData("post", "/storage/files/3f2504e0-4f89-11d3-9a0c-0305e82c3301/download-url")]
    [InlineData("GET", "/tasks/forms/reports/export")]
    [InlineData("GET", "/mobile/staff/customers/3f2504e0-4f89-11d3-9a0c-0305e82c3301/trips/export/")]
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
    public void Export_paths_are_allowed(string method, string path) =>
        Assert.True(ClosedTenantExportAccess.IsAllowed(method, path));

    [Theory]
    [InlineData("GET", "/storage/files")]
    [InlineData("GET", "/storage/files/zip")]
    [InlineData("DELETE", "/storage/files/3f2504e0-4f89-11d3-9a0c-0305e82c3301")]
    [InlineData("POST", "/storage/files//download-url")]
    [InlineData("GET", "/customers")]
    [InlineData("POST", "/customers/export/extra")]
    [InlineData("GET", "/auth/me/access")]
    [InlineData("POST", "/tasks")]
    public void Other_paths_are_not_allowed(string method, string path) =>
        Assert.False(ClosedTenantExportAccess.IsAllowed(method, path));

    [Theory]
    [InlineData("POST", "/storage/files/zip", true)]
    [InlineData("POST", "/customers/export/full-tax-ids", true)]
    [InlineData("GET", "/auth/me", false)]
    [InlineData("POST", "/auth/tenant/export-request", false)]
    public void Only_the_downloads_need_the_release(string method, string path, bool needsRelease) =>
        Assert.Equal(needsRelease, ClosedTenantExportAccess.IsExportRoute(method, path));

    [Fact]
    public void Only_the_mark_makes_a_session_export_only()
    {
        var marked = new ClaimsPrincipal(
            new ClaimsIdentity(
                [new Claim(ClosedTenantExportAccess.ClaimType, ClosedTenantExportAccess.ExportOnly)],
                "Bearer"
            )
        );

        Assert.True(ClosedTenantExportAccess.IsExportOnly(marked));
        Assert.False(ClosedTenantExportAccess.IsExportOnly(new ClaimsPrincipal(new ClaimsIdentity([], "Bearer"))));
    }
}
