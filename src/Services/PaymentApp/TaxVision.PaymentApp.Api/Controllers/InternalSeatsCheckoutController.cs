using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Results;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.PaymentApp.Application.Abstractions.Payments;
using TaxVision.PaymentApp.Application.SeatsCheckouts.Commands;
using TaxVision.PaymentApp.Application.SeatsCheckouts.Queries;
using TaxVision.PaymentApp.Domain.ValueObjects;
using Wolverine;

namespace TaxVision.PaymentApp.Api.Controllers;

/// <summary>M2M-only: Subscription invoca este endpoint (StartSeatCheckout) para crear la sesión de checkout
/// hosteada de una compra de asientos cuando el tenant no tiene método en archivo.</summary>
[ApiController]
[Route("internal/seats")]
[Authorize(Policy = "ServiceOnly")]
[AllowActorTypes(ActorType.Service)]
public sealed class InternalSeatsCheckoutController(IMessageBus bus) : ControllerBase
{
    public sealed record CreateSeatsCheckoutRequest(
        Guid TenantId,
        Guid SeatPurchaseIntentId,
        long AmountCents,
        string Currency,
        string PayerEmail,
        string SuccessUrl,
        string CancelUrl,
        string IdempotencyKey,
        /// <summary>Unidades y precio unitario del cobro, para el recibo. Opcionales: solo los llevan
        /// los cobros que tienen algo que contar, y PaymentApp los descarta si no cuadran.</summary>
        int? Quantity = null,
        long? UnitAmountCents = null,
        PaymentProviderCode? Provider = null,
        PaymentMethodKind? Method = null,
        /// <summary>SEC-M1.C — HMAC emitido por Subscription que PaymentApp verifica localmente.</summary>
        string? AmountSignature = null,
        // Descuento de la suscripción ya restado en AmountCents, y su fuente (Code | Admin).
        long? DiscountAmountCents = null,
        string? DiscountSource = null,
        string? DiscountLabel = null,
        // PRC-03: la línea del recibo armada por Subscription. Opcional.
        IReadOnlyList<BuildingBlocks.Messaging.PaymentAppIntegrationEvents.SaaSChargeLine>? Lines = null,
        // El descuento como datos, para el recibo en el idioma de la oficina.
        BuildingBlocks.Contracts.Discounts.ChargeDiscountTerms? DiscountTerms = null
    );

    [HttpPost("checkout")]
    [RateLimitExempt(
        "M2M ServiceOnly — invocado por Subscription (StartSeatCheckout); nunca expuesto al Gateway público."
    )]
    [ProducesResponseType<SeatsCheckoutResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> CreateCheckout(CreateSeatsCheckoutRequest request, CancellationToken ct)
    {
        var result = await bus.InvokeAsync<Result<SeatsCheckoutResponse>>(
            new CreateSeatsCheckoutCommand(
                request.TenantId,
                request.SeatPurchaseIntentId,
                request.AmountCents,
                request.Currency,
                request.PayerEmail,
                request.SuccessUrl,
                request.CancelUrl,
                request.IdempotencyKey,
                request.Quantity,
                request.UnitAmountCents,
                request.Provider ?? PaymentProviderCode.Stripe,
                request.Method ?? PaymentMethodKind.Card,
                request.AmountSignature,
                DiscountAmountCents: request.DiscountAmountCents,
                DiscountSource: request.DiscountSource,
                DiscountLabel: request.DiscountLabel,
                Lines: request.Lines,
                DiscountTerms: request.DiscountTerms
            ),
            ct
        );

        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    public sealed record CreateSeatReactivationCheckoutRequest(
        Guid TenantId,
        Guid SeatId,
        long AmountCents,
        string Currency,
        string PayerEmail,
        string SuccessUrl,
        string CancelUrl,
        string IdempotencyKey,
        PaymentProviderCode? Provider = null,
        PaymentMethodKind? Method = null,
        /// <summary>SEC-M1.C — HMAC emitido por Subscription (PurchaseIntentKind.SeatReactivation).</summary>
        string? AmountSignature = null,
        // Descuento de la suscripción ya restado en AmountCents, y su fuente (Code | Admin).
        long? DiscountAmountCents = null,
        string? DiscountSource = null,
        string? DiscountLabel = null,
        // El descuento como datos, para el recibo en el idioma de la oficina.
        BuildingBlocks.Contracts.Discounts.ChargeDiscountTerms? DiscountTerms = null
    );

    /// <summary>Pago para reactivar un seat Suspended/PastDue específico. Reusa el publisher de
    /// <c>SeatRenewalPaymentSucceeded</c> emitiendo el <c>SaaSPayment</c> como <c>SeatRenewal</c> con
    /// <c>TargetAggregateId = seatId</c>, de modo que el consumer existente en Subscription aplique
    /// <c>CompleteReactivation</c> por detectar estado Suspended/PastDue.</summary>
    [HttpPost("{seatId:guid}/reactivate-checkout")]
    [RateLimitExempt("M2M ServiceOnly — invocado por Subscription (StartSeatReactivationCheckout).")]
    [ProducesResponseType<SeatsCheckoutResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> CreateReactivationCheckout(
        Guid seatId,
        CreateSeatReactivationCheckoutRequest request,
        CancellationToken ct
    )
    {
        if (request.SeatId != seatId)
            return BadRequest(new Error("SeatReactivation.MismatchedSeat", "Route seatId must match body seatId."));

        var result = await bus.InvokeAsync<Result<SeatsCheckoutResponse>>(
            new CreateSeatReactivationCheckoutCommand(
                request.TenantId,
                request.SeatId,
                request.AmountCents,
                request.Currency,
                request.PayerEmail,
                request.SuccessUrl,
                request.CancelUrl,
                request.IdempotencyKey,
                request.Provider ?? PaymentProviderCode.Stripe,
                request.Method ?? PaymentMethodKind.Card,
                request.AmountSignature,
                DiscountAmountCents: request.DiscountAmountCents,
                DiscountSource: request.DiscountSource,
                DiscountLabel: request.DiscountLabel,
                DiscountTerms: request.DiscountTerms
            ),
            ct
        );

        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>Estado de un pago de asientos — lo consulta el job de reconciliación de Subscription para
    /// aprovisionar intenciones que quedaron Pending pese a un pago confirmado (evento de resultado perdido).</summary>
    [HttpGet("payments/{saaSPaymentId:guid}")]
    [RateLimitExempt("M2M ServiceOnly — invocado por el reconcile de Subscription; nunca expuesto al Gateway público.")]
    [ProducesResponseType<SeatPaymentStatusResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetPaymentStatus(
        Guid saaSPaymentId,
        [FromQuery] Guid tenantId,
        CancellationToken ct
    )
    {
        var result = await bus.InvokeAsync<Result<SeatPaymentStatusResponse>>(
            new GetSeatPaymentStatusQuery(tenantId, saaSPaymentId),
            ct
        );

        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }
}
