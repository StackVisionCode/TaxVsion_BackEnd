using System.Reflection;
using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Security;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Postmaster.Api.Authorization;
using TaxVision.Postmaster.Api.Controllers;
using TaxVision.Postmaster.Api.Idempotency;
using TaxVision.Postmaster.Api.Requests;

namespace TaxVision.Postmaster.Tests.Operations;

/// <summary>
/// V2-F8-L06 y V2-F8-L13: rutas de plataforma de Postmaster. Un permiso de plataforma por acción; las escrituras piden
/// reautenticación reciente.
/// </summary>
public sealed class PostmasterAdminControllerTests
{
    [Fact]
    public void Lives_under_the_postmaster_prefix_and_only_for_platform_admins()
    {
        var route = typeof(PostmasterAdminController).GetCustomAttribute<RouteAttribute>();
        var actors = typeof(PostmasterAdminController).GetCustomAttribute<AllowActorTypesAttribute>();

        Assert.NotNull(route);
        Assert.StartsWith("postmaster/admin", route.Template, StringComparison.Ordinal);
        Assert.NotNull(actors);
        Assert.Equal([ActorType.PlatformAdmin], actors.ActorTypes);
    }

    [Theory]
    [InlineData(nameof(PostmasterAdminController.GetDeliveryHealth))]
    [InlineData(nameof(PostmasterAdminController.GetTenantBounces))]
    [InlineData(nameof(PostmasterAdminController.ListTenantSuppressions))]
    public void Reads_require_content_metadata_read(string action) =>
        Assert.Equal([PlatformPermissions.ContentMetadataRead], Permissions(typeof(PostmasterAdminController), action));

    [Theory]
    [InlineData(nameof(PostmasterAdminController.ListSystemProviders))]
    [InlineData(nameof(PostmasterAdminController.GetSystemProvider))]
    public void System_provider_reads_accept_config_read_or_email_providers_manage(string action)
    {
        var method = typeof(PostmasterAdminController).GetMethod(action)!;

        Assert.Empty(Permissions(typeof(PostmasterAdminController), action));
        Assert.Equal(
            [PlatformPermissions.ConfigRead, PlatformPermissions.EmailProvidersManage],
            method.GetCustomAttribute<OperatorHasPermissionAttribute>()!.Permissions
        );
    }

    [Fact]
    public void Lifting_a_bounce_by_id_requires_repair_recent_authentication_and_honors_the_idempotency_key()
    {
        var method = typeof(PostmasterAdminController).GetMethod(
            nameof(PostmasterAdminController.LiftBounceSuppression)
        )!;

        Assert.Equal(
            [PlatformPermissions.OperationsRepair],
            Permissions(typeof(PostmasterAdminController), method.Name)
        );
        Assert.NotNull(method.GetCustomAttribute<RequireRecentAuthenticationAttribute>());
        Assert.NotNull(method.GetCustomAttribute<AdminIdempotentAttribute>());
        Assert.Equal(
            "tenants/{tenantId:guid}/suppressions/{suppressionId:guid}/lift-bounce",
            method.GetCustomAttribute<HttpPostAttribute>()!.Template
        );
    }

    [Fact]
    public void Lifting_a_bounce_by_address_is_retired() =>
        Assert.DoesNotContain(
            typeof(PostmasterAdminController).GetMethods(),
            m =>
                m.GetCustomAttribute<HttpPostAttribute>()?.Template
                == "tenants/{tenantId:guid}/suppressions/lift-bounce"
        );

    [Fact]
    public void System_provider_write_carries_reason_and_explicit_clear()
    {
        var properties = typeof(UpsertSystemEmailProviderRequest).GetProperties().Select(p => p.Name).ToList();

        Assert.Contains("Reason", properties);
        Assert.Contains("ClearCredentials", properties);
    }

    [Fact]
    public void System_provider_write_requires_its_own_permission_and_recent_authentication()
    {
        var action = nameof(ProvidersController.UpsertSystemProvider);

        Assert.Equal([PlatformPermissions.EmailProvidersManage], Permissions(typeof(ProvidersController), action));
        Assert.NotNull(
            typeof(ProvidersController).GetMethod(action)!.GetCustomAttribute<RequireRecentAuthenticationAttribute>()
        );
    }

    // Permisos efectivos: los de la clase y los del método se exigen juntos.
    private static string[] Permissions(Type controller, string action) =>
        controller
            .GetCustomAttributes<HasPermissionAttribute>(inherit: true)
            .Concat(controller.GetMethod(action)!.GetCustomAttributes<HasPermissionAttribute>(inherit: true))
            .Select(a => a.Policy![HasPermissionAttribute.PolicyPrefix.Length..])
            .ToArray();
}
