using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Common;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Platform;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Results;
using BuildingBlocks.Web.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Auth.Api.Common;
using TaxVision.Auth.Application.Platform.SecurityAlerts;
using TaxVision.Auth.Domain.Platform;
using Wolverine;

namespace TaxVision.Auth.Api.Controllers;

/// <summary>
/// SP-37: alertas de seguridad de la plataforma y sus umbrales. Leer pide ver eventos de seguridad; cambiar los
/// umbrales pide gestionar incidentes, reautenticación reciente y motivo.
/// </summary>
[ApiController]
[Route("auth/platform/security")]
[Authorize]
[AllowActorTypes(ActorType.PlatformAdmin)]
public sealed class PlatformSecurityAlertsController(IMessageBus bus) : ControllerBase
{
    public sealed record UpdateSecurityAlertPolicyRequest(
        int FailedLoginsPerAccount,
        int FailedLoginsPerIp,
        int FailedLoginWindowMinutes,
        int AccessDeniedPerUser,
        int AccessDeniedWindowMinutes,
        bool AlertOnPrivilegedChanges,
        bool AlertOnSupportActions,
        string? Reason
    );

    [HttpGet("alerts")]
    [HasPermission(PlatformPermissions.SecurityEventsRead)]
    [RateLimit("auth.f.user_read")]
    [ProducesResponseType<PagedResult<PlatformSecurityAlertResponse>>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Alerts(
        [FromQuery] string? kind,
        [FromQuery] DateTime? fromUtc,
        [FromQuery] DateTime? toUtc,
        CancellationToken ct,
        [FromQuery] int page = 1,
        [FromQuery] int size = 50
    ) =>
        Reply(
            await bus.InvokeAsync<Result<PagedResult<PlatformSecurityAlertResponse>>>(
                new ListPlatformSecurityAlertsQuery(
                    kind,
                    fromUtc,
                    toUtc,
                    page,
                    size,
                    HttpContext.GetPlatformOperatorStamp()
                ),
                ct
            )
        );

    [HttpGet("alert-policy")]
    [HasPermission(PlatformPermissions.SecurityEventsRead)]
    [RateLimit("auth.g.onboarding_admin_manage")]
    [ProducesResponseType<SecurityAlertPolicyView>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Policy(CancellationToken ct) =>
        Reply(await bus.InvokeAsync<Result<SecurityAlertPolicyView>>(new GetSecurityAlertPolicyQuery(), ct));

    [HttpPut("alert-policy")]
    [HasPermission(PlatformPermissions.SecurityIncidentsManage)]
    [RequireRecentAuthentication(Minutes = 10)]
    [RateLimit("auth.g.onboarding_admin_manage")]
    [ProducesResponseType<SecurityAlertPolicyView>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> UpdatePolicy(UpdateSecurityAlertPolicyRequest request, CancellationToken ct)
    {
        if (!User.TryGetUserId(out var actorUserId))
            return Unauthorized();

        return Reply(
            await bus.InvokeAsync<Result<SecurityAlertPolicyView>>(
                new UpdateSecurityAlertPolicyCommand(
                    new SecurityAlertThresholds(
                        request.FailedLoginsPerAccount,
                        request.FailedLoginsPerIp,
                        request.FailedLoginWindowMinutes,
                        request.AccessDeniedPerUser,
                        request.AccessDeniedWindowMinutes,
                        request.AlertOnPrivilegedChanges,
                        request.AlertOnSupportActions
                    ),
                    request.Reason,
                    actorUserId,
                    HttpContext.GetPlatformOperatorStamp()
                ),
                ct
            )
        );
    }

    private IActionResult Reply<T>(Result<T> result) =>
        result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
}
