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
using TaxVision.Connectors.Api.Requests;
using TaxVision.Connectors.Application.Accounts.QuotaPolicy;
using TaxVision.Connectors.Domain.Accounts;
using Wolverine;

namespace TaxVision.Connectors.Api.Controllers;

/// <summary>
/// Interruptor del tope de buzones conectados (Off, Measure, Enforce). Solo PlatformAdmin; quien cambia sale del JWT.
/// Bajo /connectors: el Gateway solo enruta ese prefijo.
/// </summary>
[ApiController]
[Route("connectors/platform/mailbox-quota-policy")]
[Authorize]
[AllowActorTypes(ActorType.PlatformAdmin)]
public sealed class MailboxQuotaPolicyController(IMessageBus bus) : ControllerBase
{
    private const int DefaultHistory = 50;

    [HttpGet]
    [HasPermission(PlatformPermissions.ConfigRead)]
    [RateLimit("connectors.f.accounts_read")]
    [ProducesResponseType<MailboxQuotaPolicyResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Get(CancellationToken ct) =>
        Ok(await bus.InvokeAsync<MailboxQuotaPolicyResponse>(new GetMailboxQuotaPolicyQuery(), ct));

    [HttpGet("history")]
    [HasPermission(PlatformPermissions.ConfigRead)]
    [RateLimit("connectors.f.accounts_read")]
    [ProducesResponseType<IReadOnlyList<MailboxQuotaPolicyChangeItem>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> History([FromQuery] int take, CancellationToken ct) =>
        Ok(
            await bus.InvokeAsync<IReadOnlyList<MailboxQuotaPolicyChangeItem>>(
                new ListMailboxQuotaPolicyChangesQuery(take > 0 ? take : DefaultHistory),
                ct
            )
        );

    [HttpPut]
    [HasPermission(PlatformPermissions.QuotaPolicyManage)]
    [RateLimit("connectors.g.accounts_manage")]
    [ProducesResponseType<MailboxQuotaPolicyResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Change(ChangeMailboxQuotaPolicyRequest request, CancellationToken ct)
    {
        if (!User.TryGetUserId(out var actorUserId))
            return Unauthorized();
        MailboxCapacityMode? mode = null;
        if (request.Mode is not null || request.AutomatedDailyCap is null)
        {
            if (
                !Enum.TryParse<MailboxCapacityMode>(request.Mode, ignoreCase: true, out var parsed)
                || !Enum.IsDefined(parsed)
            )
                return BadRequest(
                    new Error("MailboxQuotaPolicy.InvalidMode", "The mode must be Off, Measure or Enforce.")
                );
            mode = parsed;
        }

        var result = await bus.InvokeAsync<Result<MailboxQuotaPolicyResponse>>(
            new ChangeMailboxQuotaPolicyCommand(
                request.Reason,
                actorUserId,
                mode,
                request.AutomatedDailyCap,
                HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }
}
