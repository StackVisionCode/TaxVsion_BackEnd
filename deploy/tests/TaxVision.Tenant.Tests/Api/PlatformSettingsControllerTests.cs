using System.Reflection;
using BuildingBlocks.Authorization;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Security;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Tenant.Api.Controllers;
using TaxVision.Tenant.Application.Platform;

namespace TaxVision.Tenant.Tests.Api;

/// <summary>
/// V2-F8-L13: el dominio y el host de la API tienen permiso propio y piden reautenticación; ese mismo permiso
/// alcanza para leer el dominio vigente.
/// </summary>
public sealed class PlatformSettingsControllerTests
{
    [Fact]
    public void Domain_change_requires_settings_domain_manage() =>
        Assert.Equal(
            [PlatformPermissions.SettingsDomainManage],
            Permissions(nameof(PlatformSettingsController.ChangeDomain))
        );

    [Fact]
    public void Domain_change_requires_recent_authentication() =>
        Assert.NotNull(
            typeof(PlatformSettingsController)
                .GetMethod(nameof(PlatformSettingsController.ChangeDomain))!
                .GetCustomAttribute<RequireRecentAuthenticationAttribute>()
        );

    [Fact]
    public void Branding_update_keeps_branding_manage() =>
        Assert.Equal([TenantBrandingPermissions.Platform], Permissions(nameof(PlatformSettingsController.Update)));

    [Fact]
    public void Branding_read_keeps_branding_manage() =>
        Assert.Equal([TenantBrandingPermissions.Platform], Permissions(nameof(PlatformSettingsController.Get)));

    // Quien solo cambia el dominio necesita ver el dominio y el host vigentes antes de cambiarlos.
    [Fact]
    public void Domain_read_requires_settings_domain_manage()
    {
        var action = typeof(PlatformSettingsController).GetMethod(DomainReadAction);

        Assert.NotNull(action);
        Assert.Equal("domain", action.GetCustomAttribute<HttpGetAttribute>()?.Template);
        Assert.Equal([PlatformPermissions.SettingsDomainManage], Permissions(DomainReadAction));
    }

    [Fact]
    public void Domain_read_returns_only_domain_metadata()
    {
        var response = typeof(PlatformSettingsResponse).Assembly.GetType(
            "TaxVision.Tenant.Application.Platform.PlatformDomainSettingsResponse"
        );

        Assert.NotNull(response);
        Assert.Equal(
            ["ApiHost", "AppHost", "BaseDomain", "ClientHost", "UpdatedAtUtc", "Version"],
            response.GetProperties().Select(p => p.Name).Order(StringComparer.Ordinal).ToArray()
        );
    }

    [Fact]
    public void Domain_read_copies_the_current_domain_and_hosts()
    {
        var updatedAt = new DateTime(2026, 12, 4, 10, 0, 0, DateTimeKind.Utc);
        var settings = new PlatformSettingsResponse(
            7,
            "TaxOffix",
            "TaxOffix LLC",
            "taxoffix.io",
            "api.taxoffix.io",
            "app.taxoffix.io",
            "client.taxoffix.io",
            "https://taxoffix.io",
            "support@taxoffix.io",
            "billing@taxoffix.io",
            updatedAt
        );

        Assert.Equal(
            new PlatformDomainSettingsResponse(
                7,
                "taxoffix.io",
                "api.taxoffix.io",
                "app.taxoffix.io",
                "client.taxoffix.io",
                updatedAt
            ),
            PlatformDomainSettingsResponse.From(settings)
        );
    }

    private const string DomainReadAction = nameof(PlatformSettingsController.GetDomain);

    private static string[] Permissions(string action) =>
        typeof(PlatformSettingsController)
            .GetCustomAttributes<HasPermissionAttribute>(inherit: true)
            .Concat(
                typeof(PlatformSettingsController)
                    .GetMethod(action)!
                    .GetCustomAttributes<HasPermissionAttribute>(inherit: true)
            )
            .Select(a => a.Policy![HasPermissionAttribute.PolicyPrefix.Length..])
            .ToArray();
}
