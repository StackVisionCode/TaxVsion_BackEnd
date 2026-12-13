using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Results;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Notification.Api.Common;
using TaxVision.Notification.Application.Notifications.Preferences;
using TaxVision.Notification.Domain.Catalog;
using TaxVision.Notification.Domain.Notifications;
using TaxVision.Notification.Domain.Preferences;
using Wolverine;

namespace TaxVision.Notification.Api.Controllers;

/// <summary>
/// Fase 5 del plan de notificaciones dinámicas. Autoservicio: no requiere un permiso especial,
/// solo estar autenticado — el UserId sale del JWT, nunca del body (mismo patrón que
/// <see cref="PushDevicesController"/>), así que un usuario solo puede tocar sus propias
/// preferencias.
/// </summary>
[ApiController]
[Route("notifications/preferences")]
[Authorize]
[AllowActorTypes(ActorType.TenantEmployee, ActorType.TenantAdmin, ActorType.CustomerPortal, ActorType.PlatformAdmin)]
public sealed class NotificationPreferencesController(IMessageBus bus) : ControllerBase
{
    public sealed record PreferenceResponse(
        string Category,
        string Channel,
        bool Enabled,
        bool Locked,
        bool Available,
        IReadOnlyList<string> Covers
    );

    public sealed record SetPreferenceRequest(NotificationCategory Category, NotificationChannel Channel, bool Enabled);

    [HttpGet]
    [RateLimit("notification.f.preferences")]
    [ProducesResponseType<IReadOnlyList<PreferenceResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Get(CancellationToken ct)
    {
        if (!User.TryGetTenantId(out var tenantId) || !User.TryGetUserId(out var userId))
            return Unauthorized();

        var query = new GetNotificationPreferencesQuery(tenantId, userId, Audience());
        var result = await bus.InvokeAsync<Result<IReadOnlyList<NotificationPreferenceItem>>>(query, ct);
        if (result.IsFailure)
            return StatusCode(result.Error.ToHttpStatusCode(), result.Error);

        var response = result
            .Value.Select(item => new PreferenceResponse(
                item.Category.ToString(),
                item.Channel.ToString(),
                item.Enabled,
                item.Locked,
                item.Available,
                item.Covers ?? []
            ))
            .ToList();
        return Ok(response);
    }

    public sealed record MandatoryNoticeResponse(string Kind, string Category, IReadOnlyList<string> Channels);

    /// <summary>CA-24: los avisos que no se pueden apagar, para explicarlos en la misma página.</summary>
    [HttpGet("mandatory")]
    [RateLimit("notification.f.preferences")]
    [ProducesResponseType<IReadOnlyList<MandatoryNoticeResponse>>(StatusCodes.Status200OK)]
    public IActionResult Mandatory() =>
        Ok(
            Audience() == PreferenceAudience.CustomerPortal
                ? []
                : NotificationCatalog
                    .MandatoryForStaff.Select(notice => new MandatoryNoticeResponse(
                        notice.Kind,
                        notice.Category.ToString(),
                        [.. notice.Channels.Select(channel => channel.ToString())]
                    ))
                    .ToArray()
        );

    [HttpPut]
    [RateLimit("notification.g.preferences_set")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Set([FromBody] SetPreferenceRequest request, CancellationToken ct)
    {
        if (!User.TryGetTenantId(out var tenantId) || !User.TryGetUserId(out var userId))
            return Unauthorized();

        var command = new SetNotificationPreferenceCommand(
            tenantId,
            userId,
            request.Category,
            request.Channel,
            request.Enabled,
            Audience()
        );
        var result = await bus.InvokeAsync<Result>(command, ct);
        if (result.IsSuccess)
            return NoContent();
        return result.Error.Code == SetNotificationPreferenceHandler.NotAvailable.Code
            ? StatusCode(StatusCodes.Status403Forbidden, result.Error)
            : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    private PreferenceAudience Audience() =>
        User.GetActorType() == ActorType.CustomerPortal ? PreferenceAudience.CustomerPortal : PreferenceAudience.Staff;
}
