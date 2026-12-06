using System.Globalization;
using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Identity;
using BuildingBlocks.Web.Platform;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Results;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Campaigns.Api.Requests;
using TaxVision.Campaigns.Application.FreeChannels;
using TaxVision.Campaigns.Domain.FreeChannels;
using Wolverine;

namespace TaxVision.Campaigns.Api.Controllers;

/// <summary>
/// Política de plataforma de Push e In-App (topes por cliente, horas silenciosas, recurrencia mínima, frescura de
/// dispositivos, modo, señal automática e interruptores de canal). Solo PlatformAdmin; quien cambia sale del JWT.
/// </summary>
[ApiController]
[Route("campaigns/platform/free-channel-policy")]
[Authorize]
[AllowActorTypes(ActorType.PlatformAdmin)]
public sealed class FreeChannelPolicyAdminController(IMessageBus bus) : ControllerBase
{
    private const int DefaultHistory = 50;

    [HttpGet]
    [HasPermission(PlatformPermissions.ConfigRead)]
    [RateLimit("campaigns.f.get")]
    [ProducesResponseType<FreeChannelPolicyResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Get(CancellationToken ct) =>
        Ok(await bus.InvokeAsync<FreeChannelPolicyResponse>(new GetFreeChannelPolicyQuery(), ct));

    [HttpGet("history")]
    [HasPermission(PlatformPermissions.ConfigRead)]
    [RateLimit("campaigns.f.get")]
    [ProducesResponseType<IReadOnlyList<FreeChannelPolicyChangeItem>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> History([FromQuery] int take, CancellationToken ct) =>
        Ok(
            await bus.InvokeAsync<IReadOnlyList<FreeChannelPolicyChangeItem>>(
                new ListFreeChannelPolicyChangesQuery(take > 0 ? take : DefaultHistory),
                ct
            )
        );

    [HttpPut]
    [HasPermission(PlatformPermissions.QuotaPolicyManage)]
    [RateLimit("campaigns.g.create")]
    [ProducesResponseType<FreeChannelPolicyResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Change(ChangeFreeChannelPolicyRequest request, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out _, out var actorUserId))
            return Unauthorized();
        if (
            !TryParseTime(request.QuietHoursStart, out var starts) || !TryParseTime(request.QuietHoursEnd, out var ends)
        )
            return BadRequest(FreeChannelPolicyErrors.QuietHoursOutOfRange);

        var result = await bus.InvokeAsync<Result<FreeChannelPolicyResponse>>(
            new ChangeFreeChannelPolicyCommand(
                request.Reason,
                actorUserId,
                request.Mode,
                request.PushPerDay,
                request.PushPerSevenDays,
                request.InAppPerDay,
                request.InAppPerSevenDays,
                starts,
                ends,
                request.MinimumRecurrenceHours,
                request.DeviceFreshnessDays,
                request.InvalidTokenSignalEnabled,
                request.PushEnabled,
                request.InAppEnabled,
                HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    // Vacío = no cambia; si viene, tiene que ser HH:mm.
    private static bool TryParseTime(string? value, out TimeOnly? time)
    {
        time = null;
        if (string.IsNullOrWhiteSpace(value))
            return true;
        if (!TimeOnly.TryParseExact(value, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
            return false;
        time = parsed;
        return true;
    }
}
