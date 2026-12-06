using System.Reflection;
using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Security;
using TaxVision.Auth.Api.Controllers;

namespace TaxVision.Auth.Tests.Api;

/// <summary>V2-F1-L04: conceder y retirar el Owner exige owner.assign, reautenticación reciente y ser operador.</summary>
public sealed class PlatformOwnersControllerTests
{
    [Theory]
    [InlineData(nameof(PlatformOwnersController.Grant))]
    [InlineData(nameof(PlatformOwnersController.Revoke))]
    public void Grant_requires_owner_assign_and_recent_authentication(string action)
    {
        var method = typeof(PlatformOwnersController).GetMethod(action)!;

        var permissions = method
            .GetCustomAttributes<HasPermissionAttribute>()
            .Select(attribute => attribute.Policy![HasPermissionAttribute.PolicyPrefix.Length..]);
        Assert.Equal([PlatformPermissions.OperatorsOwnerAssign], permissions);
        Assert.NotNull(method.GetCustomAttribute<RequireRecentAuthenticationAttribute>());

        var actors = typeof(PlatformOwnersController).GetCustomAttribute<AllowActorTypesAttribute>()!;
        Assert.Equal([ActorType.PlatformAdmin], actors.ActorTypes);
    }
}
