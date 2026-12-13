using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Results;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Sms.Application.OptOut.Commands;
using Wolverine;

namespace TaxVision.Sms.Api.Controllers;

/// <summary>
/// PB-13 (D-75, CA-06): el cliente del portal ve si mandó STOP y puede volver a aceptar los SMS con la prueba del
/// texto que vio. Solo <see cref="ActorType.CustomerPortal"/>; el cliente sale del token.
/// </summary>
[ApiController]
[Route("sms/portal/consent")]
[Authorize]
[AllowActorTypes(ActorType.CustomerPortal)]
public sealed class PortalSmsConsentController(IMessageBus bus) : ControllerBase
{
    public sealed record ResumePortalSmsRequest(string? DisclosureText);

    [HttpGet]
    [RateLimit("sms.h.read")]
    [ProducesResponseType<PortalSmsStopResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Get(CancellationToken ct)
    {
        if (!User.TryGetTenantId(out var tenantId) || !User.TryGetCustomerId(out var customerId))
            return Unauthorized();
        var result = await bus.InvokeAsync<PortalSmsStopResponse>(new GetPortalSmsStopQuery(tenantId, customerId), ct);
        return Ok(result);
    }

    [HttpPost("resume")]
    [RateLimit("sms.h.manage")]
    [ProducesResponseType<PortalSmsStopResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Resume([FromBody] ResumePortalSmsRequest request, CancellationToken ct)
    {
        if (
            !User.TryGetTenantId(out var tenantId)
            || !User.TryGetUserId(out var userId)
            || !User.TryGetCustomerId(out var customerId)
        )
            return Unauthorized();
        var result = await bus.InvokeAsync<Result<PortalSmsStopResponse>>(
            new ResumePortalSmsCommand(tenantId, customerId, userId, request.DisclosureText),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }
}
