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
/// V2-F6-L04/L05: el operador simula y propone el cambio de plan, edición o ciclo de una oficina. Proponer exige el
/// token de la simulación, motivo, reautenticación e Idempotency-Key. PW-05: no cobra; la oficina lo aprueba en el CRM.
/// </summary>
[ApiController]
[PlatformTenantRouteGuard]
[Route("admin/subscription/tenants/{tenantId:guid}/plan-change")]
[Authorize]
[AllowActorTypes(ActorType.PlatformAdmin)]
public sealed class AdminPlanChangeController(IMessageBus bus) : ControllerBase
{
    public sealed record PlanChangePreviewRequest(string PlanCode, string? BillingCycle);

    public sealed record ChangePlanByOperatorRequest(
        string PlanCode,
        string? BillingCycle,
        string? PreviewToken,
        string? Reason
    );

    /// <summary><paramref name="PlanChangeRequestId"/> es la propuesta; vence en <paramref name="ExpiresAtUtc"/>.</summary>
    public sealed record ChangePlanByOperatorResponse(
        string Status,
        Guid? PlanChangeRequestId,
        DateTime? ExpiresAtUtc = null
    );

    [HttpPost("preview")]
    [HasPermission(PlatformPermissions.SubscriptionsManage)]
    [RateLimit("subscription.g.admin_manage")]
    [ProducesResponseType<OperatorPlanChangePreviewResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Preview(Guid tenantId, PlanChangePreviewRequest request, CancellationToken ct)
    {
        var result = await bus.InvokeAsync<Result<OperatorPlanChangePreviewResponse>>(
            new PreviewPlanChangeByOperatorQuery(tenantId, request.PlanCode, request.BillingCycle),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>202: la propuesta espera la aprobación de la oficina (PW-05). No cobra ni cambia el plan.</summary>
    [HttpPost]
    [HasPermission(PlatformPermissions.SubscriptionsManage)]
    [RequireRecentAuthentication(Minutes = 10)]
    [AdminIdempotent]
    [RateLimit("subscription.g.admin_manage")]
    [ProducesResponseType<ChangePlanByOperatorResponse>(StatusCodes.Status202Accepted)]
    [ProducesResponseType<Error>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Change(Guid tenantId, ChangePlanByOperatorRequest request, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out _, out var operatorId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<OperatorPlanChangeProposed>>(
            new ChangePlanByOperatorCommand(
                tenantId,
                request.PlanCode,
                request.BillingCycle,
                request.PreviewToken,
                request.Reason,
                operatorId,
                Operator: HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        if (result.IsFailure)
            return StatusCode(StatusOf(result.Error), result.Error);

        return Accepted(
            new ChangePlanByOperatorResponse(
                "AwaitingOfficeApproval",
                result.Value.ProposalId,
                result.Value.ExpiresAtUtc
            )
        );
    }

    // Token vencido o de otro estado: 409, la consola vuelve a simular.
    private static int StatusOf(Error error) =>
        error.Code is "Subscription.PlanChangePreviewStale" or "Subscription.PlanChangePreviewExpired"
            ? StatusCodes.Status409Conflict
            : error.ToHttpStatusCode();
}
