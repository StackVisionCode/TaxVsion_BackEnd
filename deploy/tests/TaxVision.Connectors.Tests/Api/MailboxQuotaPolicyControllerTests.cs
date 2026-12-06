using System.Reflection;
using BuildingBlocks.Authorization;
using BuildingBlocks.Web.ActorTypeAuthorization;
using Microsoft.AspNetCore.Authorization;
using TaxVision.Connectors.Api.Controllers;
using Xunit;

namespace TaxVision.Connectors.Tests.Api;

/// <summary>Política de tope de buzones: autenticación explícita y un permiso de plataforma por acción.</summary>
public sealed class MailboxQuotaPolicyControllerTests
{
    [Fact]
    public void Controller_requires_authentication() =>
        Assert.Contains(
            typeof(MailboxQuotaPolicyController).GetCustomAttributes<AuthorizeAttribute>(inherit: true),
            a => a.GetType() == typeof(AuthorizeAttribute)
        );

    [Fact]
    public void Get_requires_config_read() =>
        Assert.Equal([PlatformPermissions.ConfigRead], Permissions(nameof(MailboxQuotaPolicyController.Get)));

    [Fact]
    public void History_requires_config_read() =>
        Assert.Equal([PlatformPermissions.ConfigRead], Permissions(nameof(MailboxQuotaPolicyController.History)));

    [Fact]
    public void Put_requires_quota_policy_manage() =>
        Assert.Equal([PlatformPermissions.QuotaPolicyManage], Permissions(nameof(MailboxQuotaPolicyController.Change)));

    // Permisos efectivos: los de la clase y los del método se exigen juntos.
    private static string[] Permissions(string action) =>
        typeof(MailboxQuotaPolicyController)
            .GetCustomAttributes<HasPermissionAttribute>(inherit: true)
            .Concat(
                typeof(MailboxQuotaPolicyController)
                    .GetMethod(action)!
                    .GetCustomAttributes<HasPermissionAttribute>(inherit: true)
            )
            .Select(a => a.Policy![HasPermissionAttribute.PolicyPrefix.Length..])
            .ToArray();
}
