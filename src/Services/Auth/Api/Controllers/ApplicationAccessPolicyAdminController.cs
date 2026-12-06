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
using TaxVision.Auth.Application.ApplicationAccess.Policy;
using TaxVision.Auth.Domain.ApplicationAccess;
using Wolverine;
using ApplicationAccessMode = TaxVision.Auth.Domain.ApplicationAccess.ApplicationAccessMode;

namespace TaxVision.Auth.Api.Controllers;

/// <summary>
/// Interruptor del acceso comercial por aplicación (Off, Measure, Enforce; APP-PB). Solo PlatformAdmin, con un
/// permiso de plataforma por acción. Quien cambia sale del JWT.
/// </summary>
[ApiController]
[Route("auth/admin/application-access-policy")]
[Authorize]
[AllowActorTypes(ActorType.PlatformAdmin)]
public sealed class ApplicationAccessPolicyAdminController(IMessageBus bus) : ControllerBase
{
    private const int DefaultHistory = 50;

    /// <summary>PlatformAdmin cambia el modo con un motivo obligatorio.</summary>
    public sealed record ChangeApplicationAccessPolicyRequest(string? Mode, string? Reason);

    [HttpGet]
    [HasPermission(PlatformPermissions.ConfigRead)]
    [RateLimit("auth.g.onboarding_admin_manage")]
    [ProducesResponseType<ApplicationAccessPolicyResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Get(CancellationToken ct) =>
        Ok(await bus.InvokeAsync<ApplicationAccessPolicyResponse>(new GetApplicationAccessPolicyQuery(), ct));

    [HttpGet("history")]
    [HasPermission(PlatformPermissions.ConfigRead)]
    [RateLimit("auth.g.onboarding_admin_manage")]
    [ProducesResponseType<IReadOnlyList<ApplicationAccessPolicyChangeItem>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> History([FromQuery] int take, CancellationToken ct) =>
        Ok(
            await bus.InvokeAsync<IReadOnlyList<ApplicationAccessPolicyChangeItem>>(
                new ListApplicationAccessPolicyChangesQuery(take > 0 ? take : DefaultHistory),
                ct
            )
        );

    [HttpPut]
    [HasPermission(PlatformPermissions.ApplicationsAccessManage)]
    [RateLimit("auth.g.onboarding_admin_manage")]
    [ProducesResponseType<ApplicationAccessPolicyResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Change(ChangeApplicationAccessPolicyRequest request, CancellationToken ct)
    {
        if (!User.TryGetUserId(out var actorUserId))
            return Unauthorized();
        if (
            !Enum.TryParse<ApplicationAccessMode>(request.Mode, ignoreCase: true, out var mode) || !Enum.IsDefined(mode)
        )
            return BadRequest(PlatformApplicationAccessPolicyErrors.InvalidMode);

        var result = await bus.InvokeAsync<Result<ApplicationAccessPolicyResponse>>(
            new ChangeApplicationAccessPolicyCommand(
                request.Reason,
                actorUserId,
                mode,
                HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>
    /// Inv. 08 F4 (D2): modo del cupo de clientes con acceso (Off, Measure, Enforce), con motivo obligatorio. El cambio
    /// queda en el mismo historial y se avisa a Subscription.
    /// </summary>
    [HttpPut("portal-account-limit")]
    [HasPermission(PlatformPermissions.QuotaPolicyManage)]
    [RateLimit("auth.g.onboarding_admin_manage")]
    [ProducesResponseType<ApplicationAccessPolicyResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> ChangePortalAccountLimit(
        ChangeApplicationAccessPolicyRequest request,
        CancellationToken ct
    )
    {
        if (!User.TryGetUserId(out var actorUserId))
            return Unauthorized();
        if (
            !Enum.TryParse<ApplicationAccessMode>(request.Mode, ignoreCase: true, out var mode) || !Enum.IsDefined(mode)
        )
            return BadRequest(PlatformApplicationAccessPolicyErrors.InvalidMode);

        var result = await bus.InvokeAsync<Result<ApplicationAccessPolicyResponse>>(
            new ChangePortalAccountLimitPolicyCommand(
                request.Reason,
                actorUserId,
                mode,
                HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }
}
