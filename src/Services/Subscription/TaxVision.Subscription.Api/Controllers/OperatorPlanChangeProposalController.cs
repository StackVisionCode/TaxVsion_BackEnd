using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Identity;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Results;
using BuildingBlocks.Web.Security;
using BuildingBlocks.Web.Tenancy;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Subscription.Application.Subscriptions.Commands.ChangePlan;
using TaxVision.Subscription.Application.Subscriptions.Operator;
using Wolverine;

namespace TaxVision.Subscription.Api.Controllers;

/// <summary>
/// PW-05 (D-20): el cambio de plan que propuso un operador de TaxOffix espera a un administrador de la oficina. Verlo
/// pide <c>billing.view</c>; aprobarlo (cobra) o rechazarlo, <c>plan.change</c> y ser administrador.
/// </summary>
[ApiController]
[Route("subscriptions/plan-change/operator-proposal")]
[Authorize]
[AllowActorTypes(ActorType.TenantAdmin)]
[AllowSurface(AccessSurface.Account)]
public sealed class OperatorPlanChangeProposalController(IMessageBus bus) : ControllerBase
{
    /// <summary>Con <c>SuccessUrl</c>/<c>CancelUrl</c> el upgrade se paga por checkout; sin ellas, con la tarjeta guardada.</summary>
    public sealed record ApproveRequest(string? SuccessUrl = null, string? CancelUrl = null);

    public sealed record ApproveResponse(string Status, Guid? PlanChangeRequestId, string? CheckoutUrl);

    /// <summary>La propuesta pendiente y en plazo; 204 si no hay ninguna.</summary>
    [HttpGet]
    [HasPermission(SubscriptionPermissions.BillingView)]
    [RateLimit("subscription.f.subscription_read")]
    [ProducesResponseType<OperatorPlanChangeProposalResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Get(CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out _))
            return Unauthorized();

        var proposal = await bus.InvokeAsync<OperatorPlanChangeProposalResponse?>(
            new GetOperatorPlanChangeProposalQuery(tenantId),
            ct
        );
        return proposal is null ? NoContent() : Ok(proposal);
    }

    /// <summary>Aprueba y cobra como el cambio de la oficina: 202 si el cobro sigue en curso, 204 si quedó agendado.</summary>
    [HttpPost("{proposalId:guid}/approve")]
    [HasPermission(SubscriptionPermissions.PlanChange)]
    [RequireRecentAuthentication]
    [RateLimit("subscription.l.plan_change")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ApproveResponse>(StatusCodes.Status202Accepted)]
    public async Task<IActionResult> Approve(Guid proposalId, ApproveRequest? request, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();
        var wantsCheckout =
            !string.IsNullOrWhiteSpace(request?.SuccessUrl) && !string.IsNullOrWhiteSpace(request?.CancelUrl);
        var hasEmail = User.TryGetEmail(out var tokenEmail);
        if (wantsCheckout && !hasEmail)
            return CheckoutPayer.MissingEmail();

        var result = await bus.InvokeAsync<Result<ChangePlanResult>>(
            new ApproveOperatorPlanChangeCommand(
                tenantId,
                proposalId,
                userId,
                hasEmail ? tokenEmail : null,
                request?.SuccessUrl,
                request?.CancelUrl
            ),
            ct
        );
        if (result.IsFailure)
            return StatusCode(StatusOf(result.Error), result.Error);

        return result.Value.AwaitingPayment
            ? Accepted(
                new ApproveResponse("PaymentProcessing", result.Value.PlanChangeRequestId, result.Value.CheckoutUrl)
            )
            : NoContent();
    }

    [HttpPost("{proposalId:guid}/reject")]
    [HasPermission(SubscriptionPermissions.PlanChange)]
    [RateLimit("subscription.g.subscription_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Reject(Guid proposalId, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result>(
            new RejectOperatorPlanChangeCommand(tenantId, proposalId, userId),
            ct
        );
        return result.IsSuccess ? NoContent() : StatusCode(StatusOf(result.Error), result.Error);
    }

    // Vencida, ya decidida o con otro precio: 409, la pantalla vuelve a leer.
    private static int StatusOf(Error error) =>
        error.Code
            is "Subscription.OperatorPlanChangeExpired"
                or "Subscription.OperatorPlanChangeNotPending"
                or "Subscription.OperatorPlanChangeStale"
            ? StatusCodes.Status409Conflict
        : error.Code == "Subscription.OperatorPlanChangeNotFound" ? StatusCodes.Status404NotFound
        : error.ToHttpStatusCode();
}
