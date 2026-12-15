using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Auth.Application.OfficeExports;
using TaxVision.Auth.Domain.OfficeExports;
using Wolverine;

namespace TaxVision.Auth.Api.Controllers;

/// <summary>
/// Pedido de exportación de la oficina: su administrador lo envía desde la pantalla de bloqueo o de oficina cerrada y
/// mira cómo va. TaxOffix lo responde en la consola; las descargas se abren al renovar la sesión.
/// </summary>
[ApiController]
[Route("auth/tenant/export-request")]
[Authorize]
[AllowActorTypes(ActorType.TenantAdmin)]
[DenyPlatformAdmin]
public sealed class OfficeExportRequestController(IMessageBus bus) : ControllerBase
{
    public sealed record SendBody(OfficeExportPurpose Purpose, string? Note);

    [HttpGet]
    [RateLimit("auth.f.terms_read")]
    [ProducesResponseType<OfficeExportAccessResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Get(CancellationToken ct)
    {
        if (!User.TryGetTenantId(out var tenantId))
            return Unauthorized();
        return Ok(await bus.InvokeAsync<OfficeExportAccessResponse>(new GetOfficeExportAccessQuery(tenantId), ct));
    }

    [HttpPost]
    [RateLimit("auth.g.terms_accept")]
    [ProducesResponseType<OfficeExportAccessResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<Error>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<Error>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Send(SendBody body, CancellationToken ct)
    {
        if (!User.TryGetUserId(out var userId))
            return Unauthorized();
        var result = await bus.InvokeAsync<Result<OfficeExportAccessResponse>>(
            new SendOfficeExportRequestCommand(userId, body.Purpose, body.Note),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : OfficeExportHttp.Failure(this, result.Error);
    }
}

internal static class OfficeExportHttp
{
    public static ObjectResult Failure(ControllerBase controller, Error error) =>
        controller.StatusCode(
            error.Code switch
            {
                var code when code == OfficeExportErrors.NotFound.Code => StatusCodes.Status404NotFound,
                var code
                    when code == OfficeExportErrors.NotAvailable.Code
                        || code == OfficeExportErrors.OperatorNotAllowed.Code => StatusCodes.Status403Forbidden,
                var code
                    when code == OfficeExportErrors.AlreadyPending.Code
                        || code == OfficeExportErrors.AlreadyReleased.Code
                        || code == OfficeExportErrors.NotPending.Code => StatusCodes.Status409Conflict,
                _ => StatusCodes.Status400BadRequest,
            },
            error
        );
}
