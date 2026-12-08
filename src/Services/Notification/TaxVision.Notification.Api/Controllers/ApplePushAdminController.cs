using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Platform;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Notification.Application.Push.Apple;
using TaxVision.Notification.Domain.Pushing;
using Wolverine;

namespace TaxVision.Notification.Api.Controllers;

/// <summary>
/// Clave de Apple que hace sonar las llamadas en iPhone, para la consola. Nunca devuelve la clave. Usa el permiso de las
/// demás credenciales de envío de este servicio.
/// </summary>
[ApiController]
[Route("notifications/admin/apple-push")]
[Authorize]
[AllowActorTypes(ActorType.PlatformAdmin)]
public sealed class ApplePushAdminController(IMessageBus bus, IAppleCallPushSettings settings) : ControllerBase
{
    [HttpGet]
    [HasPermission(PlatformPermissions.EmailProvidersManage)]
    [RateLimit("notification.f.configuration_read")]
    [ProducesResponseType<AppleCallPushResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Get(CancellationToken ct) =>
        Ok(await bus.InvokeAsync<AppleCallPushResponse>(new GetAppleCallPushQuery(), ct));

    /// <summary>Una clave vacía conserva la guardada.</summary>
    public sealed record ConfigureApplePushRequest(
        bool Enabled,
        string? KeyId,
        string? TeamId,
        string? BundleId,
        bool UseSandbox,
        string? PrivateKey,
        string? Reason
    );

    /// <summary>Guarda la clave. Se prueba con Apple antes de guardar.</summary>
    [HttpPut]
    [HasPermission(PlatformPermissions.EmailProvidersManage)]
    [RequireRecentAuthentication(Minutes = 10)]
    [RateLimit("notification.g.configuration_manage")]
    [ProducesResponseType<AppleCallPushResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Configure(ConfigureApplePushRequest request, CancellationToken ct)
    {
        if (!User.TryGetUserId(out var actorUserId))
            return Unauthorized();
        var result = await bus.InvokeAsync<Result<AppleCallPushResponse>>(
            new ConfigureAppleCallPushCommand(
                new AppleCallPushInput(
                    request.Enabled,
                    request.KeyId,
                    request.TeamId,
                    request.BundleId,
                    request.UseSandbox,
                    request.PrivateKey
                ),
                request.Reason,
                actorUserId,
                HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        if (result.IsFailure)
            return StatusCode(StatusOf(result.Error), result.Error);

        // Ya está guardado: esta réplica lo usa desde la siguiente llamada.
        settings.Invalidate();
        return Ok(result.Value);
    }

    /// <summary>Pregunta a Apple si acepta la clave guardada. No hace sonar ningún teléfono.</summary>
    [HttpPost("test")]
    [HasPermission(PlatformPermissions.EmailProvidersManage)]
    [RateLimit("notification.g.configuration_manage")]
    [ProducesResponseType<AppleCallPushCheck>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Test(CancellationToken ct)
    {
        var result = await bus.InvokeAsync<Result<AppleCallPushCheck>>(
            new TestAppleCallPushCommand(HttpContext.GetPlatformOperatorStamp()),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(StatusOf(result.Error), result.Error);
    }

    private static int StatusOf(Error error) =>
        error.Code switch
        {
            "ApplePush.ActorRequired" => StatusCodes.Status403Forbidden,
            "ApplePush.Rejected" => StatusCodes.Status422UnprocessableEntity,
            "ApplePush.Unreachable" => StatusCodes.Status503ServiceUnavailable,
            _ => StatusCodes.Status400BadRequest,
        };
}
