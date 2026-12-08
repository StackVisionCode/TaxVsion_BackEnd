using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Identity;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Results;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using TaxVision.Subscription.Application.AddOns.Commands.CancelAddOn;
using TaxVision.Subscription.Application.AddOns.Commands.CancelAddOnCheckout;
using TaxVision.Subscription.Application.AddOns.Commands.PurchaseAddOn;
using TaxVision.Subscription.Application.AddOns.Commands.StartAddOnCheckout;
using TaxVision.Subscription.Application.AddOns.Queries;
using TaxVision.Subscription.Application.Seats.Commands.CancelSeatCheckout;
using Wolverine;

namespace TaxVision.Subscription.Api.Controllers;

[ApiController]
[Route("addons")]
[Authorize]
[AllowActorTypes(ActorType.TenantEmployee, ActorType.TenantAdmin, ActorType.PlatformAdmin)]
public sealed class AddOnsController(IMessageBus bus, ILogger<AddOnsController> logger) : ControllerBase
{
    [HttpGet("available")]
    [HasPermission(SubscriptionPermissions.AddOnsManage)]
    [AllowActorTypes(ActorType.TenantAdmin, ActorType.PlatformAdmin)]
    [RateLimit("subscription.f.addon_read")]
    [ProducesResponseType<IReadOnlyList<AvailableAddOnResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetAvailable(CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out _))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<IReadOnlyList<AvailableAddOnResponse>>>(
            new GetAvailableAddOnsForTenantQuery(tenantId),
            ct
        );

        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>
    /// Vista previa de la compra de un add-on (storage en el CRM): prorrateo, descuento vigente y neto, con la misma
    /// regla que el checkout. No crea nada.
    /// </summary>
    [HttpGet("quote")]
    [HasPermission(SubscriptionPermissions.AddOnsManage)]
    [AllowActorTypes(ActorType.TenantAdmin, ActorType.PlatformAdmin)]
    [RateLimit("subscription.f.addon_read")]
    [ProducesResponseType<AddOnQuoteResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetQuote(
        [FromQuery] string addOnCode,
        [FromQuery] int quantity,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out _))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<AddOnQuoteResponse>>(
            new GetAddOnQuoteQuery(tenantId, addOnCode, quantity),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>Add-ons vigentes del tenant autenticado.</summary>
    [HttpGet("tenant")]
    [RateLimit("subscription.f.addon_read")]
    [ProducesResponseType<IReadOnlyList<AddOnResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetTenantAddOns(CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out _))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<IReadOnlyList<AddOnResponse>>>(
            new GetTenantAddOnsQuery(tenantId),
            ct
        );

        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    public sealed record PurchaseAddOnRequest(string AddOnCode, int Quantity, bool AutoRenew);

    private const int MaxIdempotencyKeyLength = 64;

    [HttpPost]
    [HasPermission(SubscriptionPermissions.AddOnsManage)]
    [AllowActorTypes(ActorType.TenantAdmin, ActorType.PlatformAdmin)]
    [RateLimit("subscription.g.addon_manage")]
    [ProducesResponseType<Guid>(StatusCodes.Status201Created)]
    public async Task<IActionResult> Purchase(
        PurchaseAddOnRequest request,
        [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();

        if (idempotencyKey is { Length: > MaxIdempotencyKeyLength })
            return BadRequest(
                new Error(
                    "AddOn.InvalidIdempotencyKey",
                    $"Idempotency-Key must be at most {MaxIdempotencyKeyLength} characters."
                )
            );

        var result = await bus.InvokeAsync<Result<Guid>>(
            new PurchaseAddOnCommand(
                tenantId,
                request.AddOnCode,
                request.Quantity,
                request.AutoRenew,
                userId,
                idempotencyKey
            ),
            ct
        );

        return result.IsSuccess
            ? StatusCode(StatusCodes.Status201Created, result.Value)
            : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    // PayerEmail se ignora (el pagador sale del token); se acepta para no romper clientes desplegados.
    public sealed record StartAddOnCheckoutRequest(
        string AddOnCode,
        int Quantity,
        bool AutoRenew,
        string? PayerEmail,
        string SuccessUrl,
        string CancelUrl,
        string? Provider,
        string? Method
    );

    /// <summary>Compra por checkout hosteado, para el tenant sin método en archivo. El add-on no se activa acá:
    /// lo activa el webhook del pago.</summary>
    [HttpPost("checkout")]
    [HasPermission(SubscriptionPermissions.AddOnsManage)]
    [AllowActorTypes(ActorType.TenantAdmin, ActorType.PlatformAdmin)]
    [AllowSurface(AccessSurface.Account)]
    [RateLimit("subscription.l.addon_purchase")]
    [ProducesResponseType<StartAddOnCheckoutResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> StartCheckout(StartAddOnCheckoutRequest request, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();
        if (!User.TryGetEmail(out var payerEmail))
            return CheckoutPayer.MissingEmail();

        var result = await bus.InvokeAsync<Result<StartAddOnCheckoutResponse>>(
            new StartAddOnCheckoutCommand(
                tenantId,
                request.AddOnCode,
                request.Quantity,
                request.AutoRenew,
                payerEmail,
                request.SuccessUrl,
                request.CancelUrl,
                string.IsNullOrWhiteSpace(request.Provider) ? "Stripe" : request.Provider,
                string.IsNullOrWhiteSpace(request.Method) ? "Card" : request.Method,
                userId
            ),
            ct
        );

        if (result.IsFailure)
        {
            // Observabilidad del guard que rechaza: sin esto el landing solo ve "400 null" y el usuario no sabe
            // por qué (AddOn.MutexGroupConflict, Subscription.CannotPurchaseAddOns, etc.). El body JSON sigue
            // llevando el code; esto lo deja también en logs para el soporte.
            logger.LogWarning(
                "StartAddOnCheckout rejected tenant={TenantId} addOnCode={AddOnCode} qty={Quantity} code={Code} message={Message}",
                tenantId,
                request.AddOnCode,
                request.Quantity,
                result.Error.Code,
                result.Error.Message
            );
        }

        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    public sealed record CancelAddOnCheckoutRequest(string? Reason);

    /// <summary>Cierra una intención Pending antes de pagar: libera el guard por add-on y el UI deja de pollear.</summary>
    [HttpPost("checkout/{intentId:guid}/cancel")]
    [HasPermission(SubscriptionPermissions.AddOnsManage)]
    [AllowActorTypes(ActorType.TenantAdmin, ActorType.PlatformAdmin)]
    [AllowSurface(AccessSurface.Account)]
    [RateLimit("subscription.g.addon_manage")]
    [ProducesResponseType<CancelCheckoutResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> CancelCheckout(
        Guid intentId,
        [FromBody] CancelAddOnCheckoutRequest? request,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<CancelCheckoutResponse>>(
            new CancelAddOnCheckoutCommand(tenantId, intentId, userId, request?.Reason),
            ct
        );

        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>Al volver del proveedor el Landing pollea acá hasta que el webhook activa el add-on.</summary>
    [HttpGet("checkout/{intentId:guid}")]
    [AllowSurface(AccessSurface.Account)]
    [RateLimit("subscription.f.addon_read")]
    [ProducesResponseType<AddOnCheckoutStatusResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetCheckoutStatus(Guid intentId, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out _))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<AddOnCheckoutStatusResponse>>(
            new GetAddOnCheckoutStatusQuery(tenantId, intentId),
            ct
        );

        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <param name="AcceptStorageOverflow">Confirma cancelar un paquete de almacenamiento que la oficina todavía necesita.</param>
    public sealed record CancelAddOnRequest(string Reason, bool AcceptStorageOverflow = false);

    [HttpPost("{id:guid}/cancel")]
    [HasPermission(SubscriptionPermissions.AddOnsManage)]
    [AllowActorTypes(ActorType.TenantAdmin, ActorType.PlatformAdmin)]
    [RateLimit("subscription.g.addon_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(Error), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Cancel(Guid id, CancelAddOnRequest request, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result>(
            new RequestAddOnCancellationCommand(tenantId, id, request.Reason, userId, request.AcceptStorageOverflow),
            ct
        );

        return result.IsSuccess ? NoContent() : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }
}
