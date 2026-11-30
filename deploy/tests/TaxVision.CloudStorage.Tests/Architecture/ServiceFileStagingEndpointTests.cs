using System.Reflection;
using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Web.ActorTypeAuthorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.CloudStorage.Api.Controllers;

namespace TaxVision.CloudStorage.Tests.Architecture;

/// <summary>La zona temporal de servicio solo la usan tokens de servicio con su propio permiso.</summary>
public sealed class ServiceFileStagingEndpointTests
{
    [Fact]
    public void Staging_is_a_service_only_endpoint_with_its_own_permission()
    {
        var controller = typeof(InternalFilesController);
        var action = controller.GetMethod(nameof(InternalFilesController.StageFile))!;

        Assert.Equal("staging", action.GetCustomAttribute<HttpPostAttribute>()!.Template);
        Assert.Equal([ActorType.Service], controller.GetCustomAttribute<AllowActorTypesAttribute>()!.ActorTypes);
        Assert.Equal(
            HasPermissionAttribute.PolicyPrefix + CloudStoragePermissions.FileStage,
            action.GetCustomAttribute<HasPermissionAttribute>()!.Policy
        );
        Assert.Equal("cloudstorage.file.stage", CloudStoragePermissions.FileStage);
    }
}
