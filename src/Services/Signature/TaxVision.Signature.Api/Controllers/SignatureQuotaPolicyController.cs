using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Platform;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Results;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Signature.Api.Requests;
using TaxVision.Signature.Application.Quota.Policy;
using TaxVision.Signature.Domain.Quota;
using Wolverine;

namespace TaxVision.Signature.Api.Controllers;

/// <summary>
/// Interruptor de la cuota de solicitudes de firma (Off, Measure, Enforce). Solo PlatformAdmin; quien cambia sale del
/// JWT. Bajo /signature: el Gateway solo enruta ese prefijo.
/// </summary>
[ApiController]
[Route("signature/platform/quota-policy")]
[Authorize]
[AllowActorTypes(ActorType.PlatformAdmin)]
public sealed class SignatureQuotaPolicyController(IMessageBus bus) : ControllerBase
{
    private const int DefaultHistory = 50;

    [HttpGet]
    [HasPermission(PlatformPermissions.ConfigRead)]
    [RateLimit("signature.f.settings_read")]
    [ProducesResponseType<SignatureQuotaPolicyResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Get(CancellationToken ct) =>
        Ok(await bus.InvokeAsync<SignatureQuotaPolicyResponse>(new GetSignatureQuotaPolicyQuery(), ct));

    [HttpGet("history")]
    [HasPermission(PlatformPermissions.ConfigRead)]
    [RateLimit("signature.f.settings_read")]
    [ProducesResponseType<IReadOnlyList<SignatureQuotaPolicyChangeItem>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> History([FromQuery] int take, CancellationToken ct) =>
        Ok(
            await bus.InvokeAsync<IReadOnlyList<SignatureQuotaPolicyChangeItem>>(
                new ListSignatureQuotaPolicyChangesQuery(take > 0 ? take : DefaultHistory),
                ct
            )
        );

    [HttpPut]
    [HasPermission(PlatformPermissions.QuotaPolicyManage)]
    [RateLimit("signature.g.admin_constraints_manage")]
    [ProducesResponseType<SignatureQuotaPolicyResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Change(ChangeSignatureQuotaPolicyRequest request, CancellationToken ct)
    {
        if (!User.TryGetUserId(out var actorUserId))
            return Unauthorized();
        if (!Enum.TryParse<SignatureQuotaMode>(request.Mode, ignoreCase: true, out var mode) || !Enum.IsDefined(mode))
            return BadRequest(
                new Error("SignatureQuotaPolicy.InvalidMode", "The mode must be Off, Measure or Enforce.")
            );

        var result = await bus.InvokeAsync<Result<SignatureQuotaPolicyResponse>>(
            new ChangeSignatureQuotaPolicyCommand(
                request.Reason,
                actorUserId,
                mode,
                Operator: HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }
}
