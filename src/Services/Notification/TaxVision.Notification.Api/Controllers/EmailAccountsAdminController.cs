using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Platform;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Notification.Application.Email.Accounts;
using Wolverine;

namespace TaxVision.Notification.Api.Controllers;

/// <summary>
/// Cuentas de correo de la plataforma para la consola: la de campañas y el secreto del webhook de SMTP2GO. Nunca
/// devuelve un secreto, solo sus últimos 4.
/// </summary>
[ApiController]
[Route("notifications/admin/email-accounts")]
[Authorize]
[AllowActorTypes(ActorType.PlatformAdmin)]
public sealed class EmailAccountsAdminController(IMessageBus bus, IPlatformEmailSettingsInvalidator settings)
    : ControllerBase
{
    [HttpGet]
    [HasPermission(PlatformPermissions.EmailProvidersManage)]
    [RateLimit("notification.f.configuration_read")]
    [ProducesResponseType<IReadOnlyList<PlatformEmailAccountResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> List(CancellationToken ct) =>
        Ok(await bus.InvokeAsync<IReadOnlyList<PlatformEmailAccountResponse>>(new GetPlatformEmailAccountsQuery(), ct));

    /// <summary>Un campo vacío conserva el guardado.</summary>
    public sealed record ConfigureEmailAccountRequest(Dictionary<string, string?>? Values, string? Reason);

    /// <summary>Guarda la cuenta. Las credenciales se prueban con el proveedor antes de guardar.</summary>
    [HttpPut("{code}")]
    [HasPermission(PlatformPermissions.EmailProvidersManage)]
    [RequireRecentAuthentication(Minutes = 10)]
    [RateLimit("notification.g.configuration_manage")]
    [ProducesResponseType<PlatformEmailAccountResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Configure(string code, ConfigureEmailAccountRequest request, CancellationToken ct)
    {
        if (!User.TryGetUserId(out var actorUserId))
            return Unauthorized();
        var result = await bus.InvokeAsync<Result<PlatformEmailAccountResponse>>(
            new ConfigurePlatformEmailAccountCommand(
                code,
                request.Values ?? [],
                request.Reason,
                actorUserId,
                HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        if (result.IsFailure)
            return StatusCode(StatusOf(result.Error), result.Error);

        // Ya está guardado: esta réplica lo usa desde el siguiente envío.
        settings.Invalidate();
        return Ok(result.Value);
    }

    /// <summary>Prueba la cuenta en uso sin enviar ningún correo.</summary>
    [HttpPost("{code}/test")]
    [HasPermission(PlatformPermissions.EmailProvidersManage)]
    [RateLimit("notification.g.configuration_manage")]
    [ProducesResponseType<EmailAccountConnectionCheck>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Test(string code, CancellationToken ct)
    {
        var result = await bus.InvokeAsync<Result<EmailAccountConnectionCheck>>(
            new TestPlatformEmailAccountCommand(code, HttpContext.GetPlatformOperatorStamp()),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(StatusOf(result.Error), result.Error);
    }

    private static int StatusOf(Error error) =>
        error.Code switch
        {
            "EmailAccount.NotSupported" => StatusCodes.Status404NotFound,
            "EmailAccount.ActorRequired" => StatusCodes.Status403Forbidden,
            "EmailAccount.CredentialsRejected" => StatusCodes.Status422UnprocessableEntity,
            "EmailAccount.Unreachable" => StatusCodes.Status503ServiceUnavailable,
            _ => StatusCodes.Status400BadRequest,
        };
}
