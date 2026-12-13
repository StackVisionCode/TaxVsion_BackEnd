using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Common;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Results;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Notification.Application.Notifications.Queries;
using TaxVision.Notification.Domain.Notifications;
using Wolverine;

namespace TaxVision.Notification.Api.Controllers;

[ApiController]
[Route("notifications")]
[Authorize]
public sealed class NotificationsController(IMessageBus bus) : ControllerBase
{
    /// <summary>Historial de notificaciones del tenant (email/SMS/in-app) para auditoría y soporte.</summary>
    [HttpGet]
    // notification.log.view es delegable y declara TenantEmployee: el gate cerrado lo volvía
    // inusable para un empleado de soporte al que se le delegaba.
    [HasPermission(NotificationPermissions.LogView)]
    [AllowActorTypes(ActorType.TenantEmployee, ActorType.TenantAdmin, ActorType.PlatformAdmin)]
    [RateLimit("notification.f.list")]
    [ProducesResponseType<PagedResult<NotificationResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetNotifications(
        [FromQuery] NotificationStatus? status = null,
        [FromQuery] int page = 1,
        [FromQuery] int size = 20,
        CancellationToken ct = default
    )
    {
        if (!Guid.TryParse(User.FindFirst("tenant_id")?.Value, out var tenantId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<PagedResult<NotificationResponse>>>(
            // F3-02 (CA-20): destinatarios completos solo para administradores.
            new GetNotificationsQuery(
                tenantId,
                status,
                page,
                size,
                User.GetActorType() is ActorType.TenantAdmin or ActorType.PlatformAdmin
            ),
            ct
        );

        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }
}
