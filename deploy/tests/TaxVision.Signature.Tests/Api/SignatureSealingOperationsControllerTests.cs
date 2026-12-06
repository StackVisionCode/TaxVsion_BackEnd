using System.Reflection;
using BuildingBlocks.Authorization;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Security;
using BuildingBlocks.Web.Tenancy;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Signature.Api.Controllers;
using TaxVision.Signature.Api.Idempotency;
using Xunit;

namespace TaxVision.Signature.Tests.Api;

/// <summary>Reintento del sellado fallido desde la consola: reparación con reautenticación, idempotente y por oficina.</summary>
public sealed class SignatureSealingOperationsControllerTests
{
    private static MethodInfo Retry =>
        typeof(SignatureSealingOperationsController).GetMethod(
            nameof(SignatureSealingOperationsController.RetryFailedSealing)
        )!;

    [Fact]
    public void Retry_is_a_post_on_the_office_and_request()
    {
        var post = Retry.GetCustomAttribute<HttpPostAttribute>();

        Assert.Equal("tenants/{tenantId:guid}/requests/{requestId:guid}/retry", post?.Template);
        Assert.NotNull(Retry.GetCustomAttribute<PlatformTenantRouteGuardAttribute>());
    }

    // El resellado viejo (por solicitud) también pide contraseña reciente; el motivo ya era obligatorio.
    [Fact]
    public void The_old_reseal_requires_recent_authentication() =>
        Assert.Equal(
            10,
            typeof(SignatureAdminController)
                .GetMethod(nameof(SignatureAdminController.Reseal))!
                .GetCustomAttribute<RequireRecentAuthenticationAttribute>()
                ?.Minutes
        );

    [Fact]
    public void Retry_requires_operations_repair() =>
        Assert.Equal(
            [PlatformPermissions.OperationsRepair],
            Retry
                .GetCustomAttributes<HasPermissionAttribute>()
                .Select(a => a.Policy![HasPermissionAttribute.PolicyPrefix.Length..])
                .ToArray()
        );

    [Fact]
    public void Retry_requires_recent_authentication_and_honors_the_idempotency_key()
    {
        Assert.Equal(10, Retry.GetCustomAttribute<RequireRecentAuthenticationAttribute>()?.Minutes);
        Assert.NotNull(Retry.GetCustomAttribute<AdminIdempotentAttribute>());
    }
}
