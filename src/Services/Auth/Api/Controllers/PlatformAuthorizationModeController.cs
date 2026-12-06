using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Results;
using BuildingBlocks.Web.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Auth.Api.Common;
using TaxVision.Auth.Application.Platform.AuthorizationMode;
using TaxVision.Auth.Domain.Platform;
using Wolverine;

namespace TaxVision.Auth.Api.Controllers;

/// <summary>
/// Modo del «pasa todo» de PlatformAdmin (V2-F1-L13, DV2-11): Legacy, Observe o Enforce, global y por servicio.
/// Quien cambia sale del JWT; el cambio pide motivo y reautenticación.
/// </summary>
[ApiController]
[Route("auth/platform/authorization-mode")]
[Authorize]
[AllowActorTypes(ActorType.PlatformAdmin)]
public sealed class PlatformAuthorizationModeController(IMessageBus bus) : ControllerBase
{
    public sealed record ChangePlatformAuthorizationModeRequest(
        string? GlobalMode,
        IReadOnlyDictionary<string, string>? ServiceModes,
        string? Reason
    );

    [HttpGet]
    [HasPermission(PlatformPermissions.ConfigRead)]
    [RateLimit("auth.g.onboarding_admin_manage")]
    [ProducesResponseType<PlatformAuthorizationModeResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Get(CancellationToken ct) =>
        Ok(await bus.InvokeAsync<PlatformAuthorizationModeResponse>(new GetPlatformAuthorizationModeQuery(), ct));

    [HttpGet("history")]
    [HasPermission(PlatformPermissions.ConfigRead)]
    [RateLimit("auth.g.onboarding_admin_manage")]
    [ProducesResponseType<IReadOnlyList<PlatformAuthorizationModeChangeItem>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> History([FromQuery] int take = 50, CancellationToken ct = default) =>
        Ok(
            await bus.InvokeAsync<IReadOnlyList<PlatformAuthorizationModeChangeItem>>(
                new ListPlatformAuthorizationModeChangesQuery(take),
                ct
            )
        );

    [HttpPut]
    [HasPermission(PlatformPermissions.SecurityAuthorizationModeManage)]
    [RequireRecentAuthentication]
    [RateLimit("auth.g.onboarding_admin_manage")]
    [ProducesResponseType<PlatformAuthorizationModeResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Change(ChangePlatformAuthorizationModeRequest request, CancellationToken ct)
    {
        if (!User.TryGetUserId(out var actorUserId))
            return Unauthorized();
        if (!TryParseMode(request.GlobalMode, out var globalMode))
            return BadRequest(PlatformAuthorizationPolicyErrors.InvalidMode);

        var serviceModes = new Dictionary<string, PlatformAuthorizationMode>(StringComparer.Ordinal);
        foreach (var (service, mode) in request.ServiceModes ?? new Dictionary<string, string>())
        {
            if (!TryParseMode(mode, out var parsed))
                return BadRequest(PlatformAuthorizationPolicyErrors.InvalidMode);
            serviceModes[service] = parsed;
        }

        var result = await bus.InvokeAsync<Result<PlatformAuthorizationModeResponse>>(
            new ChangePlatformAuthorizationModeCommand(actorUserId, globalMode, serviceModes, request.Reason),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    private static bool TryParseMode(string? value, out PlatformAuthorizationMode mode) =>
        Enum.TryParse(value, ignoreCase: true, out mode) && Enum.IsDefined(mode) && !int.TryParse(value, out _);
}
