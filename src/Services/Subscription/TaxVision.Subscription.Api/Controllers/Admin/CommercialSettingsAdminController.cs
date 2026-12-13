using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Identity;
using BuildingBlocks.Web.Platform;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Results;
using BuildingBlocks.Web.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Subscription.Application.Settings;
using Wolverine;

namespace TaxVision.Subscription.Api.Controllers.Admin;

/// <summary>
/// V2-F6-L17: topes comerciales de la plataforma. Cada tope se cambia en su endpoint con su permiso, motivo y
/// reautenticación; queda auditado.
/// </summary>
[ApiController]
[Route("admin/subscription/settings/commercial")]
[Authorize]
[AllowActorTypes(ActorType.PlatformAdmin)]
public sealed class CommercialSettingsAdminController(IMessageBus bus) : ControllerBase
{
    public sealed record MaxPeriodExtensionRequest(int Days, string? Reason);

    public sealed record SalesDiscountCapRequest(int Percent, string? Reason);

    /// <summary>D-78: <c>TrialExpiredDays</c> es opcional; sin él, el plazo de la prueba vencida no cambia.</summary>
    public sealed record OfficeClosureWindowRequest(
        int UnpaidGraceDays,
        int ExportWindowDays,
        string? Reason,
        int? TrialExpiredDays = null
    );

    [HttpGet]
    [HasPermission(PlatformPermissions.SubscriptionsRead)]
    [RateLimit("subscription.g.admin_manage")]
    [ProducesResponseType<CommercialSettingsResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Get(CancellationToken ct) =>
        Ok(await bus.InvokeAsync<CommercialSettingsResponse>(new GetCommercialSettingsQuery(), ct));

    [HttpPut("period-extension")]
    [HasPermission(PlatformPermissions.SubscriptionsManage)]
    [RequireRecentAuthentication(Minutes = 10)]
    [RateLimit("subscription.g.admin_manage")]
    [ProducesResponseType<CommercialSettingsResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ChangeMaxPeriodExtension(MaxPeriodExtensionRequest request, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out _, out var operatorId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<CommercialSettingsResponse>>(
            new ChangeMaxPeriodExtensionDaysCommand(
                request.Days,
                request.Reason,
                operatorId,
                HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    [HttpPut("sales-discount-cap")]
    [HasPermission(PlatformPermissions.PricingPublish)]
    [RequireRecentAuthentication(Minutes = 10)]
    [RateLimit("subscription.g.admin_manage")]
    [ProducesResponseType<CommercialSettingsResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ChangeSalesDiscountCap(SalesDiscountCapRequest request, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out _, out var operatorId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<CommercialSettingsResponse>>(
            new ChangeSalesDiscountCapCommand(
                request.Percent,
                request.Reason,
                operatorId,
                HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>CP-03 (D-12 y D-78): días de impago, de exportación y de la prueba vencida antes de cerrar una oficina.</summary>
    [HttpPut("office-closure")]
    [HasPermission(PlatformPermissions.SubscriptionsManage)]
    [RequireRecentAuthentication(Minutes = 10)]
    [RateLimit("subscription.g.admin_manage")]
    [ProducesResponseType<CommercialSettingsResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ChangeOfficeClosureWindow(OfficeClosureWindowRequest request, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out _, out var operatorId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<CommercialSettingsResponse>>(
            new ChangeOfficeClosureWindowCommand(
                request.UnpaidGraceDays,
                request.ExportWindowDays,
                request.Reason,
                operatorId,
                HttpContext.GetPlatformOperatorStamp(),
                request.TrialExpiredDays
            ),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }
}
