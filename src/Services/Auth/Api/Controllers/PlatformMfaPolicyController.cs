using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Platform;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Results;
using BuildingBlocks.Web.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Auth.Api.Common;
using TaxVision.Auth.Application.PlatformConsole;
using Wolverine;

namespace TaxVision.Auth.Api.Controllers;

/// <summary>
/// V2-F4-L01: política MFA de la oficina de plataforma. Solo los días de dispositivo de confianza; la obligatoriedad
/// no se expone (SEC-14). Cambiar pide permiso propio, reautenticación y motivo.
/// </summary>
[ApiController]
[Route("auth/platform/security/mfa-policy")]
[Authorize]
[AllowActorTypes(ActorType.PlatformAdmin)]
public sealed class PlatformMfaPolicyController(IMessageBus bus) : ControllerBase
{
    public sealed record UpdatePlatformMfaPolicyRequest(int TrustedDeviceDays, string? Reason);

    [HttpGet]
    [HasPermission(PlatformPermissions.ConfigRead)]
    [RateLimit("auth.g.onboarding_admin_manage")]
    [ProducesResponseType<PlatformMfaPolicyView>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Get(CancellationToken ct)
    {
        var result = await bus.InvokeAsync<Result<PlatformMfaPolicyView>>(new GetPlatformMfaPolicyQuery(), ct);
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    [HttpPut]
    [HasPermission(PlatformPermissions.SecurityMfaPolicyManage)]
    [RequireRecentAuthentication(Minutes = 10)]
    [RateLimit("auth.g.onboarding_admin_manage")]
    [ProducesResponseType<PlatformMfaPolicyView>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Update(UpdatePlatformMfaPolicyRequest request, CancellationToken ct)
    {
        if (!User.TryGetUserId(out var actorUserId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<PlatformMfaPolicyView>>(
            new UpdatePlatformMfaPolicyCommand(
                request.TrustedDeviceDays,
                request.Reason,
                actorUserId,
                HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }
}
