using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Identity;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Results;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Notification.Application.Email.Sending;
using TaxVision.Notification.Application.Email.Sending.Commands;
using TaxVision.Notification.Domain.Emailing.Sending;
using Wolverine;

namespace TaxVision.Notification.Api.Controllers;

/// <summary>
/// SCR-PD (SCR-013): envío de HTML libre a destinatarios libres, SOLO para servicios internos (política
/// <c>ServiceOnly</c>, actor <c>Service</c>). Ya no lo puede llamar un usuario del CRM: mandaba cualquier contenido
/// desde el dominio de la plataforma. La oficina sale del token de servicio o del cuerpo, validada.
/// </summary>
[ApiController]
[Route("notifications/email")]
[Authorize(Policy = "ServiceOnly")]
[AllowActorTypes(ActorType.Service)]
public sealed class InternalEmailSendController(IMessageBus bus) : ControllerBase
{
    public sealed record InternalSendEmailRequest(
        Guid TenantId,
        string Subject,
        string HtmlBody,
        IReadOnlyList<EmailRecipientInput> Recipients,
        string? TextBody = null,
        EmailPriority Priority = EmailPriority.Normal,
        IReadOnlyList<Guid>? AttachmentFileIds = null,
        string? ReplyTo = null
    );

    [HttpPost("send")]
    [RateLimitExempt("ServiceOnly: lo llaman servicios internos, nunca el Gateway público.")]
    [ProducesResponseType<OutboundEmailResponse>(StatusCodes.Status202Accepted)]
    public async Task<IActionResult> Send([FromBody] InternalSendEmailRequest request, CancellationToken ct)
    {
        if (!this.TryResolveTenantId(request.TenantId, out var tenantId))
            return Forbid();

        var command = new SendEmailCommand(
            tenantId,
            request.Subject,
            request.HtmlBody,
            request.TextBody,
            request.Priority,
            request.Recipients,
            request.AttachmentFileIds,
            ReplyTo: request.ReplyTo
        );
        var result = await bus.InvokeAsync<Result<OutboundEmailResponse>>(command, ct);
        return result.IsSuccess
            ? Accepted($"/notifications/email/messages/{result.Value.Id}", result.Value)
            : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }
}
