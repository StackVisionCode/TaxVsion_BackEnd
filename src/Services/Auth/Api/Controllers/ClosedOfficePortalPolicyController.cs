using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Platform;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Results;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Auth.Api.Common;
using TaxVision.Auth.Application.Tenants.ClosedOfficePortal;
using Wolverine;

namespace TaxVision.Auth.Api.Controllers;

/// <summary>
/// CP-09 (D-91): días que el cliente del portal de una oficina cerrada puede entrar solo a descargar lo suyo. Solo
/// PlatformAdmin; leer con <c>config.read</c> y cambiar con el permiso de las políticas de sesión.
/// </summary>
[ApiController]
[Route("auth/admin/closed-office-portal-policy")]
[Authorize]
[AllowActorTypes(ActorType.PlatformAdmin)]
public sealed class ClosedOfficePortalPolicyAdminController(IMessageBus bus) : ControllerBase
{
    public sealed record UpdateClosedOfficePortalPolicyRequest(int DownloadDays, string Reason);

    [HttpGet]
    [HasPermission(PlatformPermissions.ConfigRead)]
    [RateLimit("auth.g.onboarding_admin_manage")]
    [ProducesResponseType<ClosedOfficePortalPolicyView>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Get(CancellationToken ct)
    {
        var result = await bus.InvokeAsync<Result<ClosedOfficePortalPolicyView>>(
            new GetClosedOfficePortalPolicyQuery(),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    [HttpPut]
    [HasPermission(PlatformPermissions.SecuritySessionPolicyManage)]
    [RateLimit("auth.g.onboarding_admin_manage")]
    [ProducesResponseType<ClosedOfficePortalPolicyView>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Update(UpdateClosedOfficePortalPolicyRequest request, CancellationToken ct)
    {
        if (!User.TryGetUserId(out var actorId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<ClosedOfficePortalPolicyView>>(
            new UpdateClosedOfficePortalPolicyCommand(
                request.DownloadDays,
                request.Reason,
                actorId,
                HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }
}
