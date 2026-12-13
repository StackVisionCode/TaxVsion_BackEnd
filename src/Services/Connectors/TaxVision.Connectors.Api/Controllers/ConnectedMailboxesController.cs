using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Platform;
using BuildingBlocks.Web.RateLimiting;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Connectors.Application.Platform;
using TaxVision.Connectors.Domain.Shared;
using Wolverine;

namespace TaxVision.Connectors.Api.Controllers;

/// <summary>
/// Cuentas de correo que las oficinas y su personal han conectado, con su historial. Solo Owner y Administrator de la
/// plataforma. Solo metadatos: la dirección va enmascarada y nunca hay mensajes, contraseñas ni claves.
/// </summary>
[ApiController]
[Route("connectors/platform/connected-mailboxes")]
[Authorize]
[AllowActorTypes(ActorType.PlatformAdmin)]
[HasPermission(PlatformPermissions.ConnectorsProvidersManage)]
public sealed class ConnectedMailboxesController(IMessageBus bus) : ControllerBase
{
    /// <param name="from">Cuentas con algún cambio desde esta fecha (UTC, incluida).</param>
    /// <param name="to">Cuentas con algún cambio antes de esta fecha (UTC, no incluida).</param>
    [HttpGet]
    [RateLimit("connectors.f.accounts_read")]
    [ProducesResponseType<ConnectedMailboxesResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> List(
        [FromQuery] Guid? tenantId,
        [FromQuery] ProviderCode? provider,
        [FromQuery] ConnectedMailboxSituation? situation,
        [FromQuery] bool? officeOwned,
        [FromQuery] DateTimeOffset? from,
        [FromQuery] DateTimeOffset? to,
        CancellationToken ct,
        [FromQuery] int page = 1,
        [FromQuery] int size = 25
    )
    {
        var result = await bus.InvokeAsync<Result<ConnectedMailboxesResponse>>(
            new ListConnectedMailboxesQuery(
                new ConnectedMailboxFilter(
                    tenantId,
                    provider,
                    situation,
                    officeOwned,
                    from?.UtcDateTime,
                    to?.UtcDateTime
                ),
                page,
                size,
                HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : BadRequest(result.Error);
    }

    [HttpGet("{accountId:guid}/history")]
    [RateLimit("connectors.f.accounts_read")]
    [ProducesResponseType<ConnectedMailboxHistoryResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> History(Guid accountId, CancellationToken ct)
    {
        var result = await bus.InvokeAsync<Result<ConnectedMailboxHistoryResponse>>(
            new GetConnectedMailboxHistoryQuery(accountId, HttpContext.GetPlatformOperatorStamp()),
            ct
        );
        if (result.IsSuccess)
            return Ok(result.Value);
        return result.Error == ConnectedMailboxErrors.NotFound ? NotFound(result.Error) : BadRequest(result.Error);
    }
}
