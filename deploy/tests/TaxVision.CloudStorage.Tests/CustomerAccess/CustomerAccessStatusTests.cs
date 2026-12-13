using System.Security.Claims;
using BuildingBlocks.Authorization;
using BuildingBlocks.Web.ActorTypeAuthorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using TaxVision.CloudStorage.Api.Controllers;
using TaxVision.CloudStorage.Application.Abstractions;
using Xunit;

namespace TaxVision.CloudStorage.Tests.CustomerAccess;

// PB-05 (D-06, D-85): "Preview-only" y ocultar archivos al cliente rigen sin configuración, y el CRM puede
// saber si están apagados para mostrar el aviso en vez de ofrecer reglas que no se aplican.
public sealed class CustomerAccessStatusTests
{
    [Fact]
    public void Per_item_rules_apply_without_configuration()
    {
        Assert.True(new CloudStoragePerItemAccessOptions().Enabled);
    }

    [Fact]
    public void CloudStorage_settings_keep_per_item_rules_on()
    {
        var options = new CloudStoragePerItemAccessOptions();
        CloudStorageSettings().GetSection(CloudStoragePerItemAccessOptions.SectionName).Bind(options);

        Assert.True(options.Enabled);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Status_tells_the_crm_whether_per_item_rules_apply(bool enabled)
    {
        var controller = Controller(CloudStoragePermissions.CustomerAccessManageAny);

        var result = await controller.Status(
            Options.Create(new CloudStoragePerItemAccessOptions { Enabled = enabled }),
            CancellationToken.None
        );

        var ok = Assert.IsType<OkObjectResult>(result);
        var body = Assert.IsType<CustomerAccessRulesController.CustomerAccessStatusResponse>(ok.Value);
        Assert.Equal(enabled, body.PerItemAccessEnabled);
    }

    [Fact]
    public async Task Status_needs_a_delegation_permission()
    {
        var controller = Controller();

        var result = await controller.Status(
            Options.Create(new CloudStoragePerItemAccessOptions { Enabled = true }),
            CancellationToken.None
        );

        Assert.IsType<ForbidResult>(result);
    }

    private static CustomerAccessRulesController Controller(params string[] granted) =>
        new(null!, new Granted(granted))
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity("test")) },
            },
        };

    private static IConfiguration CloudStorageSettings()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(
                dir.FullName,
                "src",
                "Services",
                "CloudStorage",
                "TaxVision.CloudStorage.Api",
                "appsettings.json"
            );
            if (File.Exists(candidate))
                return new ConfigurationBuilder().AddJsonFile(candidate).Build();
            dir = dir.Parent;
        }

        throw new FileNotFoundException("src/Services/CloudStorage/TaxVision.CloudStorage.Api/appsettings.json");
    }

    private sealed class Granted(string[] permissions) : IUserPermissionsSource
    {
        public Task<bool> HasPermissionAsync(ClaimsPrincipal user, string permission, CancellationToken ct = default) =>
            Task.FromResult(permissions.Contains(permission));
    }
}
