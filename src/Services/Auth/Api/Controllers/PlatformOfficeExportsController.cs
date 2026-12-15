using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Platform;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Auth.Application.OfficeExports;
using TaxVision.Auth.Domain.OfficeExports;
using Wolverine;

namespace TaxVision.Auth.Api.Controllers;

/// <summary>
/// Pedidos de exportación de las oficinas en la consola. Verlos pide leer oficinas (Soporte también); liberar, no
/// liberar y cambiar los plazos es solo del dueño y del administrador de la plataforma, confirmando la contraseña.
/// </summary>
[ApiController]
[Route("auth/platform/office-exports")]
[Authorize]
[AllowActorTypes(ActorType.PlatformAdmin)]
public sealed class PlatformOfficeExportsController(IMessageBus bus) : ControllerBase
{
    public sealed record ReleaseBody(string? Note);

    public sealed record DeclineBody(OfficeExportDeclineReason Reason, string? Note);

    public sealed record UpdatePolicyBody(int ReleaseDays, int ReminderDays, string? Reason);

    [HttpGet]
    [HasPermission(PlatformPermissions.TenantsRead)]
    [RateLimit("auth.f.user_read")]
    [ProducesResponseType<IReadOnlyList<OfficeExportRequestView>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> List(
        [FromQuery] OfficeExportRequestStatus? status,
        [FromQuery] Guid? tenantId,
        CancellationToken ct
    ) =>
        Ok(
            await bus.InvokeAsync<IReadOnlyList<OfficeExportRequestView>>(
                new ListOfficeExportRequestsQuery(status, tenantId),
                ct
            )
        );

    [HttpPost("{requestId:guid}/release")]
    [HasPermission(PlatformPermissions.TenantsExportsRelease)]
    [RequireRecentAuthentication(Minutes = 10)]
    [RateLimit("auth.g.user_manage")]
    [ProducesResponseType<OfficeExportRequestView>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<Error>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<Error>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Release(Guid requestId, ReleaseBody body, CancellationToken ct)
    {
        if (!User.TryGetUserId(out var userId))
            return Unauthorized();
        return Reply(
            await bus.InvokeAsync<Result<OfficeExportRequestView>>(
                new ReleaseOfficeExportCommand(userId, requestId, body.Note, HttpContext.GetPlatformOperatorStamp()),
                ct
            )
        );
    }

    [HttpPost("{requestId:guid}/decline")]
    [HasPermission(PlatformPermissions.TenantsExportsRelease)]
    [RequireRecentAuthentication(Minutes = 10)]
    [RateLimit("auth.g.user_manage")]
    [ProducesResponseType<OfficeExportRequestView>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<Error>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<Error>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Decline(Guid requestId, DeclineBody body, CancellationToken ct)
    {
        if (!User.TryGetUserId(out var userId))
            return Unauthorized();
        return Reply(
            await bus.InvokeAsync<Result<OfficeExportRequestView>>(
                new DeclineOfficeExportCommand(
                    userId,
                    requestId,
                    body.Reason,
                    body.Note,
                    HttpContext.GetPlatformOperatorStamp()
                ),
                ct
            )
        );
    }

    [HttpGet("policy")]
    [HasPermission(PlatformPermissions.TenantsRead)]
    [RateLimit("auth.f.user_read")]
    [ProducesResponseType<OfficeExportPolicyView>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetPolicy(CancellationToken ct) =>
        Ok(await bus.InvokeAsync<OfficeExportPolicyView>(new GetOfficeExportPolicyQuery(), ct));

    [HttpPut("policy")]
    [HasPermission(PlatformPermissions.TenantsExportsRelease)]
    [RequireRecentAuthentication(Minutes = 10)]
    [RateLimit("auth.g.user_manage")]
    [ProducesResponseType<OfficeExportPolicyView>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> UpdatePolicy(UpdatePolicyBody body, CancellationToken ct)
    {
        if (!User.TryGetUserId(out var userId))
            return Unauthorized();
        var result = await bus.InvokeAsync<Result<OfficeExportPolicyView>>(
            new UpdateOfficeExportPolicyCommand(
                body.ReleaseDays,
                body.ReminderDays,
                body.Reason,
                userId,
                HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : OfficeExportHttp.Failure(this, result.Error);
    }

    private ObjectResult Reply(Result<OfficeExportRequestView> result) =>
        result.IsSuccess ? Ok(result.Value) : OfficeExportHttp.Failure(this, result.Error);
}
