using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Identity;
using BuildingBlocks.Web.Platform;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Results;
using BuildingBlocks.Web.Security;
using BuildingBlocks.Web.Tenancy;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Subscription.Api.Idempotency;
using TaxVision.Subscription.Application.Subscriptions.Operator;
using Wolverine;

namespace TaxVision.Subscription.Api.Controllers.Admin;

/// <summary>
/// V2-F6-L17: el operador extiende el período pagado de una oficina. Exige la versión que vio (409 si cambió), motivo,
/// reautenticación e Idempotency-Key. El máximo de días vive en la base.
/// </summary>
[ApiController]
[PlatformTenantRouteGuard]
[Route("admin/subscription/tenants/{tenantId:guid}/period-extension")]
[Authorize]
[AllowActorTypes(ActorType.PlatformAdmin)]
public sealed class AdminPeriodExtensionController(IMessageBus bus) : ControllerBase
{
    public sealed record ExtendPeriodRequest(int Days, long ExpectedVersion, string? Reason);

    [HttpPost]
    [HasPermission(PlatformPermissions.SubscriptionsExtensionsManage)]
    [RequireRecentAuthentication(Minutes = 10)]
    [AdminIdempotent]
    [RateLimit("subscription.g.admin_manage")]
    [ProducesResponseType<PeriodExtensionResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Extend(Guid tenantId, ExtendPeriodRequest request, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out _, out var operatorId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<PeriodExtensionResponse>>(
            new ExtendSubscriptionPeriodCommand(
                tenantId,
                request.Days,
                request.ExpectedVersion,
                request.Reason,
                operatorId,
                Operator: HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(StatusOf(result.Error), result.Error);
    }

    // Otra versión, o algo en vuelo: 409, la consola recarga la oficina.
    private static int StatusOf(Error error) =>
        error.Code is "Subscription.VersionConflict" or "Subscription.RenewalInProgress"
            ? StatusCodes.Status409Conflict
            : error.ToHttpStatusCode();
}
