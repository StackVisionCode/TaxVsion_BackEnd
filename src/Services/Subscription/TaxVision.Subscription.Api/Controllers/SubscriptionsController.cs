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
using TaxVision.Subscription.Application.Billing.Commands.SetBillingPreference;
using TaxVision.Subscription.Application.Billing.Commands.StartPaymentMethodSetup;
using TaxVision.Subscription.Application.Billing.Queries;
using TaxVision.Subscription.Application.Seats.Commands.CancelSeatCheckout;
using TaxVision.Subscription.Application.Subscriptions.Commands.Activate;
using TaxVision.Subscription.Application.Subscriptions.Commands.Cancel;
using TaxVision.Subscription.Application.Subscriptions.Commands.CancelPendingPlanChange;
using TaxVision.Subscription.Application.Subscriptions.Commands.CancelRenewalCheckout;
using TaxVision.Subscription.Application.Subscriptions.Commands.CancelUpgradePlanChange;
using TaxVision.Subscription.Application.Subscriptions.Commands.ChangePlan;
using TaxVision.Subscription.Application.Subscriptions.Commands.Reactivate;
using TaxVision.Subscription.Application.Subscriptions.Commands.Renew;
using TaxVision.Subscription.Application.Subscriptions.Commands.Resume;
using TaxVision.Subscription.Application.Subscriptions.Commands.StartRenewalCheckout;
using TaxVision.Subscription.Application.Subscriptions.Commands.Suspend;
using TaxVision.Subscription.Application.Subscriptions.Discounts;
using TaxVision.Subscription.Application.Subscriptions.Queries;
using TaxVision.Subscription.Application.Usage.Queries;
using Wolverine;

namespace TaxVision.Subscription.Api.Controllers;

/// <summary>
/// Suscripción del TENANT (la firma contable) a la plataforma TaxVision — nunca un cliente
/// final. Staff-only en todas las acciones (algunas TenantAdmin, otras PlatformAdmin, ambas
/// dentro del set staff); confirmado: cero referencias a customer_id en todo el servicio.
/// </summary>
[ApiController]
[Route("subscriptions")]
[Authorize]
[AllowActorTypes(ActorType.TenantEmployee, ActorType.TenantAdmin, ActorType.PlatformAdmin)]
public sealed class SubscriptionsController(IMessageBus bus) : ControllerBase
{
    /// <summary>
    /// Suscripción base del tenant autenticado (plan, límites, renovación, estado). Los asientos (seats)
    /// se consultan por separado — ver /seats.
    ///
    /// <para>
    /// A5 (A6.4) — los campos comerciales (plan, precio, límites, motivo de suspensión, fallo de cobro)
    /// solo salen con <c>billing.view</c>. Sin el permiso la respuesta conserva la misma forma con esos
    /// campos vacíos, en vez de un 403: el shell del CRM pide este endpoint con cualquier token de staff
    /// y un 403 le apagaría el banner de ciclo de vida a todos los empleados. Para el banner, usar
    /// <c>GET subscriptions/me/status</c>, que no lleva nada comercial.
    /// </para>
    /// </summary>
    [HttpGet("me")]
    [RateLimit("subscription.f.subscription_read")]
    [ProducesResponseType<MySubscriptionResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetMySubscription(
        [FromServices] IUserPermissionsSource permissions,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out _))
            return Unauthorized();

        // IUserPermissionsSource, no ClaimsPrincipal.HasPermission: el claim `perm` dejó de emitirse
        // (RBAC Fase 7.5.9) y la fuente de verdad es la proyección local, que además resta los denies.
        var canViewBilling = await permissions.HasPermissionAsync(User, SubscriptionPermissions.BillingView, ct);

        var result = await bus.InvokeAsync<Result<MySubscriptionResponse>>(
            new GetMySubscriptionQuery(tenantId, canViewBilling),
            ct
        );

        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>
    /// Estado de la suscripción para el banner de ciclo de vida: si el acceso está cortado, hasta cuándo
    /// y si este usuario puede arreglarlo. **Sin ningún dato comercial** — ni plan, ni precio, ni
    /// límites—, así que cualquier empleado lo puede pedir sin exponer la facturación de la oficina.
    /// </summary>
    [HttpGet("me/status")]
    [RateLimit("subscription.f.subscription_read")]
    [ProducesResponseType<MySubscriptionStatusResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetMySubscriptionStatus(
        [FromServices] IUserPermissionsSource permissions,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out _))
            return Unauthorized();

        // Poder gestionar, no poder ver: cambiar el plan es plan.change; billing.view solo lee.
        var canManageBilling = await permissions.HasPermissionAsync(User, SubscriptionPermissions.PlanChange, ct);

        var result = await bus.InvokeAsync<Result<MySubscriptionStatusResponse>>(
            new GetMySubscriptionStatusQuery(tenantId, canManageBilling),
            ct
        );

        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>
    /// Consumo de la oficina por clave medible: estado, límite y origen de la foto, y el consumo de las claves cuyo
    /// dueño ya lo publica. Sesión de oficina, sin permiso propio; el desglose comercial (valor del plan, add-ons,
    /// vencimiento de la excepción, qué se puede comprar) solo con <c>billing.view</c>, con la misma forma.
    /// </summary>
    [HttpGet("me/usage")]
    [RateLimit("subscription.f.subscription_read")]
    [ProducesResponseType<IReadOnlyList<MyUsageItemResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetMyUsage([FromServices] IUserPermissionsSource permissions, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out _))
            return Unauthorized();

        var canViewBilling = await permissions.HasPermissionAsync(User, SubscriptionPermissions.BillingView, ct);
        var result = await bus.InvokeAsync<Result<IReadOnlyList<MyUsageItemResponse>>>(
            new GetMyUsageQuery(tenantId, canViewBilling),
            ct
        );

        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>
    /// Todo lo que el Account (Manage subscription, en el Landing) muestra del lado de Subscription: plan
    /// contratado, período, cambio pendiente, asientos y catálogo de add-ons con su elegibilidad. Los
    /// asientos usados los sabe Auth, así que el front compone con GET /auth/tenants/limits.
    /// </summary>
    [HttpGet("me/account")]
    [HasPermission(SubscriptionPermissions.BillingView)]
    [AllowActorTypes(ActorType.TenantAdmin)]
    [AllowSurface(AccessSurface.Account)]
    [RateLimit("subscription.f.subscription_read")]
    [ProducesResponseType<AccountSubscriptionResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> GetAccountSubscription(CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out _))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<AccountSubscriptionResponse>>(
            new GetAccountSubscriptionQuery(tenantId),
            ct
        );

        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    public sealed record RedeemDiscountCodeRequest(string Code);

    /// <summary>El owner canjea un código: queda como descuento de la suscripción (409 si ya tiene uno).</summary>
    [HttpPost("me/discount/redeem")]
    [HasPermission(SubscriptionPermissions.PlanChange)]
    [AllowActorTypes(ActorType.TenantAdmin)]
    [AllowSurface(AccessSurface.Account)]
    [RateLimit("subscription.g.subscription_manage")]
    [ProducesResponseType<SubscriptionDiscountView>(StatusCodes.Status200OK)]
    public async Task<IActionResult> RedeemDiscountCode(RedeemDiscountCodeRequest request, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<SubscriptionDiscountView>>(
            new RedeemSubscriptionDiscountCodeCommand(tenantId, request.Code ?? string.Empty, userId),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>El descuento vigente de la oficina (204 si no tiene). Lo muestra el Account, solo lectura.</summary>
    [HttpGet("me/discount")]
    [HasPermission(SubscriptionPermissions.BillingView)]
    [AllowActorTypes(ActorType.TenantAdmin)]
    [AllowSurface(AccessSurface.Account)]
    [RateLimit("subscription.f.subscription_read")]
    [ProducesResponseType<SubscriptionDiscountView>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> GetMyDiscount(CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out _))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<SubscriptionDiscountView?>>(
            new GetSubscriptionDiscountQuery(tenantId),
            ct
        );
        if (result.IsFailure)
            return StatusCode(result.Error.ToHttpStatusCode(), result.Error);
        return result.Value is null ? NoContent() : Ok(result.Value);
    }

    /// <summary><paramref name="BillingCycle"/> es opcional ("Monthly"/"Yearly") — se manda
    /// junto con el plan en el mismo request. Null mantiene el ciclo actual. Un downgrade (o
    /// un cambio sin diferencia de precio) aplica inmediato, sin cargo, sin crédito, sin
    /// reembolso. Un upgrade calcula el prorrateo del período en curso y requiere confirmar el
    /// cobro antes de aplicarse — la respuesta es 202 con un estado a pollear, no 204: el plan
    /// NO cambia en esta misma request.</summary>
    /// <summary>Con <c>SuccessUrl</c>/<c>CancelUrl</c> (y el email del pagador) el upgrade se cobra por
    /// checkout hosteado — el único camino para un tenant sin método en archivo. Sin ellas, off-session.</summary>
    public sealed record ChangePlanRequest(
        string PlanCode,
        string? BillingCycle = null,
        string? PayerEmail = null,
        string? SuccessUrl = null,
        string? CancelUrl = null
    );

    public sealed record ChangePlanResponse(string Status, Guid? PlanChangeRequestId, string? CheckoutUrl);

    /// <summary>Qué pasaría con este cambio, antes de confirmarlo: cuánto se cobra y cuándo, o desde cuándo
    /// aplica el plan más barato, y si la oficina entra en el cupo del plan destino.</summary>
    [HttpGet("change-plan/preview")]
    [HasPermission(SubscriptionPermissions.BillingView)]
    [AllowActorTypes(ActorType.TenantAdmin, ActorType.PlatformAdmin)]
    [AllowSurface(AccessSurface.Account)]
    [RateLimit("subscription.f.subscription_read")]
    [ProducesResponseType<PlanChangePreviewResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> PreviewPlanChange(
        [FromQuery] string planCode,
        [FromQuery] string? billingCycle,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out _))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<PlanChangePreviewResponse>>(
            new GetPlanChangePreviewQuery(tenantId, planCode, billingCycle),
            ct
        );

        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    [HttpPost("change-plan")]
    [HasPermission(SubscriptionPermissions.PlanChange)]
    [AllowActorTypes(ActorType.TenantAdmin, ActorType.PlatformAdmin)]
    [AllowSurface(AccessSurface.Account)]
    [RequireRecentAuthentication]
    [RateLimit("subscription.l.plan_change")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ChangePlanResponse>(StatusCodes.Status202Accepted)]
    public async Task<IActionResult> ChangePlan(ChangePlanRequest request, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();
        // Con checkout, el pagador es el usuario del token.
        var wantsCheckout =
            !string.IsNullOrWhiteSpace(request.SuccessUrl) && !string.IsNullOrWhiteSpace(request.CancelUrl);
        var hasEmail = User.TryGetEmail(out var tokenEmail);
        if (wantsCheckout && !hasEmail)
            return CheckoutPayer.MissingEmail();

        var result = await bus.InvokeAsync<Result<ChangePlanResult>>(
            new ChangePlanCommand(
                tenantId,
                request.PlanCode,
                request.BillingCycle,
                userId,
                hasEmail ? tokenEmail : null,
                request.SuccessUrl,
                request.CancelUrl
            ),
            ct
        );

        if (result.IsFailure)
            return StatusCode(result.Error.ToHttpStatusCode(), result.Error);

        return result.Value.AwaitingPayment
            ? Accepted(
                new ChangePlanResponse("PaymentProcessing", result.Value.PlanChangeRequestId, result.Value.CheckoutUrl)
            )
            : NoContent();
    }

    /// <summary><paramref name="BillingCycle"/> opcional ("Monthly"/"Yearly") — elegir el
    /// ciclo justo al activar. Null mantiene el que ya tenía el trial (Monthly por defecto).
    /// Self-service: paga ya en vez de esperar a que termine el trial. Solo funciona en
    /// Trialing — dispara un cobro real vía PaymentApp con el precio del ciclo elegido. Si el
    /// cobro falla (sin método de pago, tarjeta rechazada, etc.) la suscripción queda en
    /// PastDue, igual que cualquier renovación fallida.</summary>
    public sealed record ActivateRequest(string? BillingCycle = null);

    [HttpPost("activate")]
    [HasPermission(SubscriptionPermissions.PlanChange)]
    [AllowActorTypes(ActorType.TenantAdmin, ActorType.PlatformAdmin)]
    [RateLimit("subscription.g.subscription_activate")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Activate([FromBody] ActivateRequest? request, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result>(
            new ActivateSubscriptionCommand(tenantId, request?.BillingCycle, userId),
            ct
        );

        return result.IsSuccess ? NoContent() : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>Renovación/reactivación self-service por HOSTED-CHECKOUT (Expiración/Dunning, Fase 4): para el
    /// owner cuya suscripción cayó en lapso (PastDue/Suspended/Expired) y no tiene método en archivo.
    /// Crea la sesión de checkout y devuelve la URL de redirect; al confirmarse el pago (webhook) la suscripción
    /// vuelve a Active. Solo TenantAdmin/PlatformAdmin — que no quedan bloqueados por billing y pueden entrar a
    /// pagar aunque la oficina esté cortada.</summary>
    // PayerEmail se ignora (el pagador sale del token); se acepta para no romper clientes desplegados.
    public sealed record RenewCheckoutRequest(
        string? PayerEmail,
        string SuccessUrl,
        string CancelUrl,
        string? Provider = null,
        string? Method = null,
        // "Pay what's due": asientos y add-ons elegidos. Sin estos campos, se renueva solo el plan.
        IReadOnlyList<Guid>? SeatIds = null,
        IReadOnlyList<Guid>? AddOnIds = null
    );

    /// <summary>"Pay what's due": lo vencido (plan, asientos y add-ons) con lo que cuesta ponerlo al día.</summary>
    [HttpGet("me/due")]
    [HasPermission(SubscriptionPermissions.PlanChange)]
    [AllowActorTypes(ActorType.TenantAdmin, ActorType.PlatformAdmin)]
    [AllowSurface(AccessSurface.Account)]
    [RateLimit("subscription.g.subscription_manage")]
    [ProducesResponseType<DuePaymentView>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetDue(CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out _))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<DuePaymentView>>(new GetDuePaymentQuery(tenantId), ct);
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    [HttpPost("me/renew-checkout")]
    [HasPermission(SubscriptionPermissions.PlanChange)]
    [AllowActorTypes(ActorType.TenantAdmin, ActorType.PlatformAdmin)]
    [AllowSurface(AccessSurface.Account)]
    [RateLimit("subscription.l.renew_checkout")]
    [ProducesResponseType<StartRenewalCheckoutResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> StartRenewCheckout(RenewCheckoutRequest request, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();
        if (!User.TryGetEmail(out var payerEmail))
            return CheckoutPayer.MissingEmail();

        var result = await bus.InvokeAsync<Result<StartRenewalCheckoutResponse>>(
            new StartRenewalCheckoutCommand(
                tenantId,
                payerEmail,
                request.SuccessUrl,
                request.CancelUrl,
                request.Provider ?? "Stripe",
                request.Method ?? "Card",
                userId,
                request.SeatIds,
                request.AddOnIds
            ),
            ct
        );

        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    public sealed record CancelRenewalCheckoutRequestBody(string? Reason);

    /// <summary>Cancela una renovación Pending antes de pagar: el owner cerró la pasarela y queremos que el UI
    /// deje de mostrar "Finish payment" en el banner de ciclo de vida.</summary>
    [HttpPost("me/renew-checkout/{intentId:guid}/cancel")]
    [HasPermission(SubscriptionPermissions.PlanChange)]
    [AllowActorTypes(ActorType.TenantAdmin, ActorType.PlatformAdmin)]
    [AllowSurface(AccessSurface.Account)]
    [RateLimit("subscription.g.subscription_manage")]
    [ProducesResponseType<CancelCheckoutResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> CancelRenewCheckout(
        Guid intentId,
        [FromBody] CancelRenewalCheckoutRequestBody? body,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<CancelCheckoutResponse>>(
            new CancelRenewalCheckoutCommand(tenantId, intentId, userId, body?.Reason),
            ct
        );

        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    public sealed record CancelUpgradeRequestBody(string? Reason);

    /// <summary>Cancela el upgrade AwaitingPayment del tenant (único por tenant). Idempotente: si no hay upgrade
    /// pendiente, devuelve <c>alreadyCancelled: true</c>.</summary>
    [HttpPost("plan-change/upgrade/cancel")]
    [HasPermission(SubscriptionPermissions.PlanChange)]
    [AllowActorTypes(ActorType.TenantAdmin, ActorType.PlatformAdmin)]
    [AllowSurface(AccessSurface.Account)]
    [RateLimit("subscription.g.subscription_manage")]
    [ProducesResponseType<CancelCheckoutResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> CancelPendingUpgrade(
        [FromBody] CancelUpgradeRequestBody? body,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<CancelCheckoutResponse>>(
            new CancelUpgradePlanChangeCommand(tenantId, userId, body?.Reason),
            ct
        );

        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>Estado de una intención de renovación self-service — el front lo pollea tras volver del checkout
    /// hasta <c>Provisioned</c>/<c>Failed</c>.</summary>
    [HttpGet("me/renew-checkout/{intentId:guid}")]
    [AllowSurface(AccessSurface.Account)]
    [RateLimit("subscription.f.subscription_read")]
    [ProducesResponseType<RenewalCheckoutStatusResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetRenewCheckoutStatus(Guid intentId, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out _))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<RenewalCheckoutStatusResponse>>(
            new GetRenewalCheckoutStatusQuery(tenantId, intentId),
            ct
        );

        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>
    /// Cambio de plan pendiente (diferido a fin de período), si existe alguno. A5 (A6.4) — pasa a exigir
    /// <c>billing.view</c>: nombra el plan destino y su precio, y ningún frontend lo consume todavía, así
    /// que cerrarlo no le quita acceso a nadie.
    /// </summary>
    [HttpGet("plan-change")]
    [HasPermission(SubscriptionPermissions.BillingView)]
    [RateLimit("subscription.f.subscription_read")]
    [ProducesResponseType<PendingPlanChangeResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetPendingPlanChange(CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out _))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<PendingPlanChangeResponse?>>(
            new GetPendingPlanChangeQuery(tenantId),
            ct
        );

        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>Deshacer un downgrade agendado no mueve dinero ni quita nada: no pide step-up.</summary>
    [HttpPost("plan-change/cancel")]
    [HasPermission(SubscriptionPermissions.PlanChange)]
    [AllowActorTypes(ActorType.TenantAdmin, ActorType.PlatformAdmin)]
    [AllowSurface(AccessSurface.Account)]
    [RateLimit("subscription.g.subscription_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> CancelPendingPlanChange(CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result>(new CancelPendingPlanChangeCommand(tenantId, userId), ct);

        return result.IsSuccess ? NoContent() : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>Deshace la cancelación programada. No cobra nada ni pide step-up: no quita nada.</summary>
    [HttpPost("resume")]
    [HasPermission(SubscriptionPermissions.PlanChange)]
    [AllowActorTypes(ActorType.TenantAdmin, ActorType.PlatformAdmin)]
    [AllowSurface(AccessSurface.Account)]
    [RateLimit("subscription.g.subscription_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Resume(CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result>(new ResumeSubscriptionCommand(tenantId, userId), ct);

        return result.IsSuccess ? NoContent() : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    public sealed record CancelRequest(string Reason);

    /// <summary>Cancelación self-service: NO corta nada ahora. El período ya está pagado, así que el acceso
    /// sigue hasta el fin y ahí expira; sin reembolso (D7). Se deshace con <c>POST subscriptions/resume</c>.</summary>
    [HttpPost("cancel")]
    [HasPermission(SubscriptionPermissions.PlanChange)]
    [AllowActorTypes(ActorType.TenantAdmin, ActorType.PlatformAdmin)]
    [AllowSurface(AccessSurface.Account)]
    [RequireRecentAuthentication]
    [RateLimit("subscription.g.subscription_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Cancel(CancelRequest request, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result>(new CancelSubscriptionCommand(tenantId, request.Reason, userId), ct);

        return result.IsSuccess ? NoContent() : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    public sealed record SuspendRequest(string Reason);

    /// <summary>Suspensión administrativa (impago, violación de políticas). Solo plataforma.</summary>
    [PlatformTenantRouteGuard]
    [HttpPatch("{tenantId:guid}/suspend")]
    [HasPermission(PlatformPermissions.SubscriptionsManage)]
    [RequireRecentAuthentication(Minutes = 10)]
    [AllowActorTypes(ActorType.PlatformAdmin)]
    [RateLimit("subscription.g.admin_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Suspend(Guid tenantId, SuspendRequest request, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out _, out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result>(
            new SuspendSubscriptionCommand(
                tenantId,
                request.Reason,
                userId,
                Operator: HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );

        return result.IsSuccess ? NoContent() : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    [PlatformTenantRouteGuard]
    [HttpPatch("{tenantId:guid}/reactivate")]
    [HasPermission(PlatformPermissions.SubscriptionsManage)]
    [RequireRecentAuthentication(Minutes = 10)]
    [AllowActorTypes(ActorType.PlatformAdmin)]
    [RateLimit("subscription.g.admin_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Reactivate(Guid tenantId, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out _, out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result>(
            new ReactivateSubscriptionCommand(tenantId, userId, Operator: HttpContext.GetPlatformOperatorStamp()),
            ct
        );

        return result.IsSuccess ? NoContent() : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    public sealed record SetBillingPreferenceRequest(
        string Mode,
        string? ProviderCode,
        string? ConsentText,
        string? ConsentTextVersion
    );

    /// <summary>Lista los métodos de pago habilitados hoy para que el Landing arme el picker "Choose how
    /// to pay" antes de arrancar add-on/seats/renewal/plan checkouts. Proxyfica a PaymentApp (dueño del
    /// catálogo). Sin este endpoint el landing hardcodeaba Stripe y rompía a tenants que onboardearon
    /// con PayPal — ver <c>IAccountPaymentOptionsClient</c>.</summary>
    [HttpGet("me/payment-options")]
    [HasPermission(SubscriptionPermissions.BillingView)]
    [AllowActorTypes(ActorType.TenantAdmin, ActorType.PlatformAdmin)]
    [AllowSurface(AccessSurface.Account)]
    [RateLimit("subscription.f.subscription_read")]
    [ProducesResponseType<AccountPaymentOptionsResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetPaymentOptions(CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out _))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<AccountPaymentOptionsResponse>>(
            new GetAccountPaymentOptionsQuery(tenantId),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>Devuelve la preferencia de cobro vigente del tenant (Automatic/Manual)
    /// con la metadata del mandate activo cuando aplica. Default Manual si el tenant nunca eligió.</summary>
    [HttpGet("me/billing-preference")]
    [HasPermission(SubscriptionPermissions.BillingView)]
    [AllowActorTypes(ActorType.TenantAdmin, ActorType.PlatformAdmin)]
    [AllowSurface(AccessSurface.Account)]
    [RateLimit("subscription.f.subscription_read")]
    [ProducesResponseType<BillingPreferenceResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetBillingPreference(CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out _))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<BillingPreferenceResponse>>(
            new GetBillingPreferenceQuery(tenantId),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>Fija la preferencia (Automatic requiere step-up: autoriza cobros
    /// futuros sin interacción del usuario). Captura IP+UA de la request para el mandate.</summary>
    [HttpPost("me/billing-preference")]
    [HasPermission(SubscriptionPermissions.PlanChange)]
    [AllowActorTypes(ActorType.TenantAdmin, ActorType.PlatformAdmin)]
    [AllowSurface(AccessSurface.Account)]
    [RequireRecentAuthentication]
    [RateLimit("subscription.g.subscription_manage")]
    [ProducesResponseType<BillingPreferenceResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> SetBillingPreference(SetBillingPreferenceRequest request, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();

        var ip = HttpContext.Connection.RemoteIpAddress?.ToString();
        var userAgent = Request.Headers.UserAgent.ToString();

        var result = await bus.InvokeAsync<Result<BillingPreferenceResponse>>(
            new SetBillingPreferenceCommand(
                TenantId: tenantId,
                ActorUserId: userId,
                Mode: request.Mode,
                ProviderCode: request.ProviderCode,
                ConsentText: request.ConsentText,
                ConsentTextVersion: request.ConsentTextVersion,
                ConsentIpAddress: ip,
                ConsentUserAgent: string.IsNullOrWhiteSpace(userAgent) ? null : userAgent
            ),
            ct
        );
        if (result.IsFailure)
            return StatusCode(result.Error.ToHttpStatusCode(), result.Error);

        // Se responde con la lectura completa: trae la tarjeta ya guardada y la web no la pide otra vez.
        return await GetBillingPreference(ct);
    }

    public sealed record StartPaymentMethodSetupRequest(
        string? PayerEmail = null,
        string? SuccessUrl = null,
        string? CancelUrl = null
    );

    /// <summary>Abre un hosted-checkout en modo "setup" (NO cobra) para que el tenant reemplace la tarjeta
    /// default guardada off-session. Solo tiene sentido en modo Automatic — el handler rechaza Manual.
    /// Requiere step-up porque alterar el método de cobro es side-effectful.</summary>
    [HttpPost("me/payment-method/setup-session")]
    [HasPermission(SubscriptionPermissions.PlanChange)]
    [AllowActorTypes(ActorType.TenantAdmin, ActorType.PlatformAdmin)]
    [AllowSurface(AccessSurface.Account)]
    [RequireRecentAuthentication]
    [RateLimit("subscription.g.subscription_manage")]
    [ProducesResponseType<StartPaymentMethodSetupResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> StartPaymentMethodSetup(
        [FromBody] StartPaymentMethodSetupRequest? body,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();

        if (!User.TryGetEmail(out var email))
            return CheckoutPayer.MissingEmail();

        var successUrl = string.IsNullOrWhiteSpace(body?.SuccessUrl)
            ? $"{Request.Scheme}://{Request.Host}/account/plan?checkout=success"
            : body!.SuccessUrl;
        var cancelUrl = string.IsNullOrWhiteSpace(body?.CancelUrl)
            ? $"{Request.Scheme}://{Request.Host}/account/plan?checkout=cancelled"
            : body!.CancelUrl;

        var result = await bus.InvokeAsync<Result<StartPaymentMethodSetupResponse>>(
            new StartPaymentMethodSetupCommand(tenantId, email, successUrl, cancelUrl, userId),
            ct
        );

        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>Renovación manual (mientras no exista Billing). Solo plataforma.</summary>
    [PlatformTenantRouteGuard]
    [HttpPost("{tenantId:guid}/renew")]
    [HasPermission(PlatformPermissions.SubscriptionsManage)]
    [RequireRecentAuthentication(Minutes = 10)]
    [AdminIdempotent]
    [AllowActorTypes(ActorType.PlatformAdmin)]
    [RateLimit("subscription.g.admin_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Renew(Guid tenantId, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out _, out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result>(
            new RenewTenantSubscriptionCommand(tenantId, userId, Operator: HttpContext.GetPlatformOperatorStamp()),
            ct
        );

        return result.IsSuccess ? NoContent() : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }
}
