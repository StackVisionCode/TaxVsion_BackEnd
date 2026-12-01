using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Common;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Results;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Notification.Application.Email.Branding;
using Wolverine;

namespace TaxVision.Notification.Api.Controllers;

/// <summary>
/// SCR-PB: «Send test email» de la marca de correo. El destinatario es SIEMPRE el correo del usuario del token; el
/// cuerpo no puede traer otro. Límite: 5 cada 10 minutos por usuario (429 con Retry-After).
/// </summary>
[ApiController]
[Route("notifications/email/branding-test")]
[Authorize]
[AllowActorTypes(ActorType.TenantEmployee, ActorType.TenantAdmin)]
public sealed class EmailBrandingTestController(IMessageBus bus) : ControllerBase
{
    /// <summary>Solo el idioma del correo de prueba (<c>en</c> o <c>es</c>).</summary>
    public sealed record BrandingTestRequest(string? Locale);

    [HttpPost]
    [HasPermission(TenantBrandingPermissions.Manage)]
    [RateLimit("notification.g.branding_test")]
    [ProducesResponseType<BrandingTestEmailResult>(StatusCodes.Status202Accepted)]
    public async Task<IActionResult> Send([FromBody] BrandingTestRequest? request, CancellationToken ct)
    {
        if (!User.TryGetTenantId(out var tenantId) || !User.TryGetUserId(out var userId))
            return Forbid();

        var result = await bus.InvokeAsync<Result<BrandingTestEmailResult>>(
            new SendBrandingTestEmailCommand(
                tenantId,
                userId,
                User.TryGetEmail(out var email) ? email : null,
                request?.Locale,
                HttpContext.TraceIdentifier
            ),
            ct
        );
        if (result.IsSuccess)
            return Accepted(result.Value);
        return result.Error.Code == "EmailBranding.TestRecipientUnavailable"
            ? Conflict(result.Error)
            : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }
}
