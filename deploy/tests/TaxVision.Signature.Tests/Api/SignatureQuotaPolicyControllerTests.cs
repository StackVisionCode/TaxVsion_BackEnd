using System.Reflection;
using BuildingBlocks.Authorization;
using BuildingBlocks.Web.ActorTypeAuthorization;
using Microsoft.AspNetCore.Authorization;
using TaxVision.Signature.Api.Controllers;
using Xunit;

namespace TaxVision.Signature.Tests.Api;

/// <summary>Política de cupo de firmas: autenticación explícita y un permiso de plataforma por acción.</summary>
public sealed class SignatureQuotaPolicyControllerTests
{
    [Fact]
    public void Controller_requires_authentication() =>
        Assert.Contains(
            typeof(SignatureQuotaPolicyController).GetCustomAttributes<AuthorizeAttribute>(inherit: true),
            a => a.GetType() == typeof(AuthorizeAttribute)
        );

    [Fact]
    public void Get_requires_config_read() =>
        Assert.Equal([PlatformPermissions.ConfigRead], Permissions(nameof(SignatureQuotaPolicyController.Get)));

    [Fact]
    public void History_requires_config_read() =>
        Assert.Equal([PlatformPermissions.ConfigRead], Permissions(nameof(SignatureQuotaPolicyController.History)));

    [Fact]
    public void Put_requires_quota_policy_manage() =>
        Assert.Equal(
            [PlatformPermissions.QuotaPolicyManage],
            Permissions(nameof(SignatureQuotaPolicyController.Change))
        );

    // Permisos efectivos: los de la clase y los del método se exigen juntos.
    private static string[] Permissions(string action) =>
        typeof(SignatureQuotaPolicyController)
            .GetCustomAttributes<HasPermissionAttribute>(inherit: true)
            .Concat(
                typeof(SignatureQuotaPolicyController)
                    .GetMethod(action)!
                    .GetCustomAttributes<HasPermissionAttribute>(inherit: true)
            )
            .Select(a => a.Policy![HasPermissionAttribute.PolicyPrefix.Length..])
            .ToArray();
}
