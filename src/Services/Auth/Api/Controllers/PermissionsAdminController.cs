using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Platform;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Results;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Auth.Application.Permissions.Admin.Commands;
using Wolverine;

namespace TaxVision.Auth.Api.Controllers;

/// <summary>Break-glass de PlatformAdmin para el subsistema de autorización RBAC async.
/// PlatformAdmin-only: opera sobre usuarios de CUALQUIER tenant (el propio handler sella el tenant
/// del usuario objetivo), así que "cross-tenant" no aplica acá.
/// <para>
/// Son reparaciones de plataforma: exigen <see cref="PlatformPermissions.OperationsRepair"/> (PlatformOnly).
/// </para></summary>
[ApiController]
[Route("auth/permissions/admin")]
[Authorize]
[AllowActorTypes(ActorType.PlatformAdmin)]
[HasPermission(PlatformPermissions.OperationsRepair)]
public sealed class PermissionsAdminController(IMessageBus bus) : ControllerBase
{
    /// <summary>Re-publica <c>UserRolesChangedIntegrationEvent</c> para el usuario, con su set de
    /// roles/permisos actual, de modo que cada microservicio re-materialice su proyección local de
    /// permisos. Recuperación para cuando la proyección quedó ausente/desincronizada en algún
    /// servicio sin necesitar reiniciar Auth. No bumpea la versión (no invalida JWT vigentes).</summary>
    [HttpPost("users/{userId:guid}/reproject")]
    [RateLimit("auth.g.onboarding_admin_manage")]
    [ProducesResponseType<ReprojectUserPermissionsResult>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ReprojectUser(Guid userId, CancellationToken ct)
    {
        var result = await bus.InvokeAsync<Result<ReprojectUserPermissionsResult>>(
            new ReprojectUserPermissionsCommand(userId, HttpContext.GetPlatformOperatorStamp()),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>Repara una cuenta que quedó como PlatformAdmin dentro de una oficina (cambio manual en
    /// la base): la vuelve TenantAdmin, re-proyecta sus permisos en todos los servicios y corta sus
    /// sesiones para que el próximo login traiga el tipo de actor correcto.</summary>
    [HttpPost("users/{userId:guid}/restore-tenant-admin")]
    [RateLimit("auth.g.onboarding_admin_manage")]
    [ProducesResponseType<RestoreTenantAdminResult>(StatusCodes.Status200OK)]
    public async Task<IActionResult> RestoreTenantAdmin(Guid userId, CancellationToken ct)
    {
        if (!User.TryGetUserId(out var requesterId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<RestoreTenantAdminResult>>(
            new RestoreTenantAdminCommand(userId, requesterId, HttpContext.GetPlatformOperatorStamp()),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }
}
