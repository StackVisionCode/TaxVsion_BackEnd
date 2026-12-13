using System.Reflection;
using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Security;
using TaxVision.CloudStorage.Api.Controllers;

namespace TaxVision.CloudStorage.Tests.Api;

/// <summary>PC-20: bloquear un archivo es solo de un operador, con permiso propio y reautenticación reciente.</summary>
public sealed class EvidenceBlockAdminControllerAuthorizationTests
{
    private static readonly Type Controller = typeof(EvidenceBlockAdminController);

    [Fact]
    public void Only_a_platform_admin_with_its_own_permission_gets_in()
    {
        Assert.Equal([ActorType.PlatformAdmin], Controller.GetCustomAttribute<AllowActorTypesAttribute>()!.ActorTypes);
        Assert.Equal(
            HasPermissionAttribute.PolicyPrefix + CloudStoragePermissions.ModerationBlock,
            Controller.GetCustomAttribute<HasPermissionAttribute>()!.Policy
        );
    }

    [Theory]
    [InlineData(nameof(EvidenceBlockAdminController.Block))]
    [InlineData(nameof(EvidenceBlockAdminController.Unblock))]
    public void Blocking_and_undoing_require_recent_authentication(string action) =>
        Assert.Equal(
            10,
            Controller.GetMethod(action)!.GetCustomAttribute<RequireRecentAuthenticationAttribute>()?.Minutes
        );
}
