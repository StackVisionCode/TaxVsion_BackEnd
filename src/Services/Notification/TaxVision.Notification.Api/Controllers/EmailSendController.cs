using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Common;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Results;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Notification.Api.Common;
using TaxVision.Notification.Application.Email.Sending;
using TaxVision.Notification.Application.Email.Sending.Commands;
using TaxVision.Notification.Application.Email.Sending.Queries;
using TaxVision.Notification.Domain.Emailing.Sending;
using Wolverine;

namespace TaxVision.Notification.Api.Controllers;

/// <summary>
/// Envío de correos (individual y por plantilla) e historial de mensajes salientes. El envío es
/// asíncrono: los endpoints devuelven 202 y el mensaje se entrega por evento durable fuera del request.
/// El transporte real detrás de <c>POST send</c> es <c>IEmailDeliveryService</c>, que tiene un segundo
/// camino (Postmaster) detrás del mismo contrato; este controller no cambia según cuál esté activo
/// porque ya es asíncrono de punta a punta.
/// NR-18: destinatarios y asuntos son datos de la oficina; el operador de plataforma no entra (403).
/// </summary>
[ApiController]
[Route("notifications/email")]
[Authorize]
[AllowActorTypes(ActorType.TenantEmployee, ActorType.TenantAdmin, ActorType.PlatformAdmin)]
[DenyPlatformAdmin]
public sealed class EmailSendController(IMessageBus bus) : ControllerBase
{
    // SCR-PD (SCR-013): POST "send" (HTML y destinatarios libres) pasó a InternalEmailSendController, solo para
    // servicios internos. Aquí queda la lectura del historial de salientes.

    [HttpGet("messages")]
    [HasPermission(NotificationPermissions.EmailView)]
    [RateLimit("notification.f.email_read")]
    [ProducesResponseType<PagedResult<OutboundEmailResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> List(
        [FromQuery] EmailStatus? status = null,
        [FromQuery] int page = 1,
        [FromQuery] int size = 20,
        CancellationToken ct = default
    )
    {
        if (!User.TryGetTenantId(out var tenantId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<PagedResult<OutboundEmailResponse>>>(
            new GetOutboundEmailsQuery(tenantId, status, page, size),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    [HttpGet("messages/{id:guid}")]
    [HasPermission(NotificationPermissions.EmailView)]
    [RateLimit("notification.f.email_read")]
    [ProducesResponseType<OutboundEmailResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetById(Guid id, CancellationToken ct)
    {
        if (!User.TryGetTenantId(out var tenantId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<OutboundEmailResponse>>(
            new GetOutboundEmailByIdQuery(id, tenantId),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }
}
