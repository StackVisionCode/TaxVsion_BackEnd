using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Common;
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
using TaxVision.Subscription.Application.AddOns.Commands.RenewAddOn;
using TaxVision.Subscription.Application.Admin.Queries;
using TaxVision.Subscription.Application.Entitlements.Commands.RecalculateEntitlements;
using TaxVision.Subscription.Application.Entitlements.Commands.RecalculateEntitlementsForAllPlans;
using TaxVision.Subscription.Application.Entitlements.Commands.RecalculateEntitlementsForPlan;
using TaxVision.Subscription.Application.Seats.Commands.RenewSeat;
using Wolverine;

namespace TaxVision.Subscription.Api.Controllers.Admin;

/// <summary>Consultas administrativas cross-tenant. Solo PlatformAdmin — un tenant admin
/// no puede ver datos de otros tenants.</summary>
[ApiController]
[Route("admin/subscription")]
[Authorize]
[AllowActorTypes(ActorType.PlatformAdmin)]
public sealed class AdminController(IMessageBus bus) : ControllerBase
{
    [HttpGet("upcoming-renewals")]
    [HasPermission(PlatformPermissions.SubscriptionsRead)]
    [RateLimit("subscription.f.admin_read")]
    [ProducesResponseType<IReadOnlyList<UpcomingRenewalResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetUpcomingRenewals([FromQuery] int daysAhead, CancellationToken ct)
    {
        var result = await bus.InvokeAsync<Result<IReadOnlyList<UpcomingRenewalResponse>>>(
            new GetUpcomingRenewalsQuery(daysAhead),
            ct
        );

        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    [HttpGet("expired-seats")]
    [HasPermission(PlatformPermissions.SubscriptionsRead)]
    [RateLimit("subscription.f.admin_read")]
    [ProducesResponseType<PagedResult<AdminSeatResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetExpiredSeats(
        [FromQuery] int page,
        [FromQuery] int pageSize,
        CancellationToken ct
    )
    {
        var result = await bus.InvokeAsync<Result<PagedResult<AdminSeatResponse>>>(
            new GetExpiredSeatsQuery(page, pageSize),
            ct
        );

        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    [HttpGet("past-due-subscriptions")]
    [HasPermission(PlatformPermissions.SubscriptionsRead)]
    [RateLimit("subscription.f.admin_read")]
    [ProducesResponseType<PagedResult<AdminSubscriptionResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetPastDueSubscriptions(
        [FromQuery] int page,
        [FromQuery] int pageSize,
        CancellationToken ct
    )
    {
        var result = await bus.InvokeAsync<Result<PagedResult<AdminSubscriptionResponse>>>(
            new GetPastDueSubscriptionsQuery(page, pageSize),
            ct
        );

        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>
    /// Fuerza el recalculo del TenantEntitlementSnapshot de un tenant y republica
    /// TenantEntitlementsChangedIntegrationEvent — via de escape operativa para reconciliar un
    /// tenant que quedo con una suscripcion valida pero sin snapshot (p.ej. por una falla
    /// transitoria en un intento anterior). Idempotente: recalcula desde el estado actual,
    /// no cambia nada del lado de la suscripcion/seats/add-ons.
    /// </summary>
    [PlatformTenantRouteGuard]
    [HttpPost("tenants/{tenantId:guid}/recalculate-entitlements")]
    [HasPermission(PlatformPermissions.SubscriptionsManage)]
    [RateLimit("subscription.g.admin_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> RecalculateEntitlements(Guid tenantId, CancellationToken ct)
    {
        var result = await bus.InvokeAsync<Result>(
            new RecalculateEntitlementsCommand(tenantId, Operator: HttpContext.GetPlatformOperatorStamp()),
            ct
        );
        return result.IsSuccess ? NoContent() : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>Extiende un período de seat sin cobro. Herramienta de soporte (compensación, error de
    /// cobro ajeno al tenant); un tenant nunca se renueva gratis.</summary>
    [PlatformTenantRouteGuard]
    [HttpPost("tenants/{tenantId:guid}/seats/{seatId:guid}/renew")]
    [HasPermission(PlatformPermissions.SubscriptionsManage)]
    [RequireRecentAuthentication(Minutes = 10)]
    [AdminIdempotent]
    [RateLimit("subscription.g.admin_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> RenewSeat(Guid tenantId, Guid seatId, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out _, out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result>(
            new RenewSeatCommand(tenantId, seatId, userId, Operator: HttpContext.GetPlatformOperatorStamp()),
            ct
        );
        return result.IsSuccess ? NoContent() : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>Extiende un período de add-on sin cobro. Mismo criterio que <see cref="RenewSeat"/>.</summary>
    [PlatformTenantRouteGuard]
    [HttpPost("tenants/{tenantId:guid}/addons/{tenantAddOnId:guid}/renew")]
    [HasPermission(PlatformPermissions.SubscriptionsManage)]
    [RequireRecentAuthentication(Minutes = 10)]
    [AdminIdempotent]
    [RateLimit("subscription.g.admin_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> RenewAddOn(Guid tenantId, Guid tenantAddOnId, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out _, out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result>(
            new RenewAddOnCommand(tenantId, tenantAddOnId, userId, Operator: HttpContext.GetPlatformOperatorStamp()),
            ct
        );
        return result.IsSuccess ? NoContent() : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>
    /// Recalculo masivo: encola el recalculo de entitlements de TODOS los tenants del plan y republica
    /// su TenantEntitlementsChangedIntegrationEvent. Se usa tras editar los modulos de un plan para
    /// propagar el cambio sin intervencion manual. Devuelve cuantos tenants se encolaron.
    /// </summary>
    [HttpPost("plans/{planId:guid}/recalculate-entitlements")]
    [HasPermission(PlatformPermissions.SubscriptionsManage)]
    [RateLimit("subscription.g.admin_manage")]
    [ProducesResponseType<int>(StatusCodes.Status202Accepted)]
    public async Task<IActionResult> RecalculateEntitlementsForPlan(Guid planId, CancellationToken ct)
    {
        var result = await bus.InvokeAsync<Result<int>>(
            new RecalculateEntitlementsForPlanCommand(planId, Operator: HttpContext.GetPlatformOperatorStamp()),
            ct
        );
        return result.IsSuccess
            ? Accepted(new { queuedTenants = result.Value })
            : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>
    /// Backfill masivo de TODA la flota: encola el recalculo de entitlements de todos los planes
    /// publicados (y por ende de todos sus tenants) y republica su TenantEntitlementsChangedIntegrationEvent.
    /// Idempotente y determinista — via de escape para reconciliar a los tenants EXISTENTES tras un cambio
    /// de forma de los entitlements (p.ej. el cupo efectivo de staff MaxStaffUsers). No afecta a los tenants
    /// nuevos: recalculan solos al crearse, republicar solo recomputa el mismo valor. Devuelve cuantos planes
    /// se encolaron.
    /// </summary>
    [HttpPost("recalculate-entitlements/all")]
    [HasPermission(PlatformPermissions.SubscriptionsManage)]
    [RateLimit("subscription.g.admin_manage")]
    [ProducesResponseType<int>(StatusCodes.Status202Accepted)]
    public async Task<IActionResult> RecalculateEntitlementsForAllPlans(CancellationToken ct)
    {
        var result = await bus.InvokeAsync<Result<int>>(
            new RecalculateEntitlementsForAllPlansCommand(Operator: HttpContext.GetPlatformOperatorStamp()),
            ct
        );
        return result.IsSuccess
            ? Accepted(new { queuedPlans = result.Value })
            : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }
}
