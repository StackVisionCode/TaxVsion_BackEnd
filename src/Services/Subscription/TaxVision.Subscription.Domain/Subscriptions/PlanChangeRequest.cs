using BuildingBlocks.Domain;
using BuildingBlocks.Results;
using TaxVision.Subscription.Domain.ValueObjects;

namespace TaxVision.Subscription.Domain.Subscriptions;

/// <summary>
/// Solicitud de upgrade de la suscripción base. SIEMPRE cobra el precio COMPLETO del plan
/// destino — sin prorrateo, sin diferencia de precio, sin crédito. Queda en
/// <see cref="PlanChangeRequestStatus.AwaitingPayment"/> hasta que PaymentApp confirme el
/// cobro — <see cref="TenantSubscription.ChangePlan"/> no se llama hasta ese momento (y
/// cuando se llama, también reinicia el ciclo de facturación desde cero, ver
/// <see cref="TenantSubscription.CompleteUpgradeCharge"/>). Un downgrade no usa esta entidad
/// — ver <see cref="PendingDowngrade"/>. Entidad hija de <see cref="TenantSubscription"/>: su
/// configuración EF requiere ValueGeneratedNever() (ver guardrail de persistencia).
/// </summary>
public sealed class PlanChangeRequest : BaseEntity
{
    public Guid TenantSubscriptionId { get; private set; }
    public Guid TenantId { get; private set; }
    public Guid FromPlanId { get; private set; }
    public Guid FromPlanVersionId { get; private set; }
    public string FromPlanCode { get; private set; } = default!;
    public Guid ToPlanId { get; private set; }
    public Guid ToPlanVersionId { get; private set; }
    public string ToPlanCode { get; private set; } = default!;

    /// <summary>Null = mantener el ciclo de facturación actual, no se pidió cambiarlo.</summary>
    public BillingCycle? ToBillingCycle { get; private set; }
    public PlanChangeRequestStatus Status { get; private set; }

    [UserReference(
        UserReferenceKind.Provenance,
        Note = "Actor de registro; el cobro y el aprovisionamiento siguen igual sin él."
    )]
    public Guid RequestedByUserId { get; private set; }
    public DateTime RequestedAtUtc { get; private set; }
    public DateTime? AppliedAtUtc { get; private set; }
    public DateTime? FailedAtUtc { get; private set; }

    /// <summary>Precio COMPLETO del plan destino, en centavos — nunca una diferencia
    /// prorrateada. Siempre > 0: un upgrade siempre cobra algo (si el plan destino fuera más
    /// barato o igual, esto es un downgrade y no crea este tipo de request).</summary>
    public long ChargeAmountCents { get; private set; }
    public string ChargeCurrency { get; private set; } = default!;

    /// <summary>Clave de idempotencia del cobro publicado a PaymentApp — la genera el caller
    /// (Application layer), no este agregado, para no acoplar Domain a IdempotencyKeyFactory.</summary>
    public string PaymentIdempotencyKey { get; private set; } = default!;
    public Guid? SaaSPaymentId { get; private set; }

    /// <summary>SUB-13: true = se cobra por redirect. Un off-session tampoco tiene URL y su cobro sigue en curso:
    /// esto es lo que los distingue.</summary>
    public bool UsesHostedCheckout { get; private set; }

    /// <summary>URL del checkout hosteado, cuando el upgrade se cobra por redirect en vez de off-session.
    /// Mientras la sesión no caduque, el usuario puede retomar ese pago en vez de abrir otro.</summary>
    public string? CheckoutUrl { get; private set; }
    public DateTime? CheckoutExpiresAtUtc { get; private set; }
    public DateTime? CancelledAtUtc { get; private set; }
    public DateTime? ExpiredAtUtc { get; private set; }

    [UserReference(UserReferenceKind.Provenance)]
    public Guid? CancelledByUserId { get; private set; }
    public string? CancelReason { get; private set; }

    /// <summary>SUB-15: lo que este upgrade quitó al pedirse. Si no se paga, vuelve a quedar agendado.</summary>
    public Guid? ReplacedDowngradeId { get; private set; }
    public DateTime? ReplacedCancellationAtUtc { get; private set; }
    public string? ReplacedCancellationReason { get; private set; }

    private readonly List<PlanChangeLine> _lines = [];

    /// <summary>Desglose de lo cobrado (plan y extras). Vacío en las solicitudes de antes del cambio de ciclo.</summary>
    public IReadOnlyCollection<PlanChangeLine> Lines => _lines;

    private PlanChangeRequest() { }

    /// <summary>Fija el desglose del cobro: tiene que sumar exactamente lo que se cobra.</summary>
    /// <summary>Descuento del cobro (ya restado de <see cref="ChargeAmountCents"/>), su fuente y su etiqueta.</summary>
    public long? DiscountAmountCents { get; private set; }
    public string? DiscountSource { get; private set; }
    public string? DiscountLabel { get; private set; }

    /// <summary>Las líneas van a precio bruto: suman lo cobrado más el descuento.</summary>
    internal Result AttachLines(IReadOnlyList<PlanChangeLine> lines)
    {
        if (lines.Count == 0 || lines.Sum(line => line.AmountCents) != ChargeAmountCents + (DiscountAmountCents ?? 0))
            return Result.Failure(
                new Error("PlanChangeRequest.LinesMismatch", "The charge breakdown does not add up to the charge.")
            );

        _lines.Clear();
        _lines.AddRange(lines);
        return Result.Success();
    }

    public static Result<PlanChangeRequest> Create(
        Guid tenantSubscriptionId,
        Guid tenantId,
        Guid fromPlanId,
        Guid fromPlanVersionId,
        string fromPlanCode,
        Guid toPlanId,
        Guid toPlanVersionId,
        string toPlanCode,
        BillingCycle? toBillingCycle,
        Guid requestedByUserId,
        DateTime nowUtc,
        long chargeAmountCents,
        string chargeCurrency,
        string paymentIdempotencyKey,
        bool usesHostedCheckout = false,
        PlanChangeDiscount? discount = null
    )
    {
        if (tenantSubscriptionId == Guid.Empty)
            return Result.Failure<PlanChangeRequest>(
                new Error("PlanChangeRequest.InvalidSubscription", "TenantSubscriptionId is required.")
            );

        if (tenantId == Guid.Empty)
            return Result.Failure<PlanChangeRequest>(
                new Error("PlanChangeRequest.InvalidTenant", "TenantId is required.")
            );

        if (fromPlanId == toPlanId && fromPlanVersionId == toPlanVersionId && toBillingCycle is null)
            return Result.Failure<PlanChangeRequest>(
                new Error("PlanChangeRequest.SamePlan", "Target plan is the same as the current plan.")
            );

        if (chargeAmountCents <= 0)
            return Result.Failure<PlanChangeRequest>(
                new Error("PlanChangeRequest.InvalidChargeAmount", "An upgrade must charge a positive amount.")
            );

        if (string.IsNullOrWhiteSpace(chargeCurrency))
            return Result.Failure<PlanChangeRequest>(
                new Error("PlanChangeRequest.InvalidCurrency", "Currency is required.")
            );

        if (string.IsNullOrWhiteSpace(paymentIdempotencyKey))
            return Result.Failure<PlanChangeRequest>(
                new Error("PlanChangeRequest.MissingIdempotencyKey", "An idempotency key is required.")
            );

        return Result.Success(
            new PlanChangeRequest
            {
                TenantSubscriptionId = tenantSubscriptionId,
                TenantId = tenantId,
                FromPlanId = fromPlanId,
                FromPlanVersionId = fromPlanVersionId,
                FromPlanCode = fromPlanCode,
                ToPlanId = toPlanId,
                ToPlanVersionId = toPlanVersionId,
                ToPlanCode = toPlanCode,
                ToBillingCycle = toBillingCycle,
                Status = PlanChangeRequestStatus.AwaitingPayment,
                RequestedByUserId = requestedByUserId,
                RequestedAtUtc = nowUtc,
                ChargeAmountCents = chargeAmountCents,
                ChargeCurrency = chargeCurrency,
                PaymentIdempotencyKey = paymentIdempotencyKey,
                UsesHostedCheckout = usesHostedCheckout,
                DiscountAmountCents = discount is { Cents: > 0 } ? discount.Cents : null,
                DiscountSource = discount is { Cents: > 0 } ? discount.Source : null,
                DiscountLabel = discount is { Cents: > 0 } ? discount.Label : null,
            }
        );
    }

    internal void RememberReplaced(Guid? downgradeId, DateTime? cancellationAtUtc, string? cancellationReason)
    {
        ReplacedDowngradeId = downgradeId;
        ReplacedCancellationAtUtc = cancellationAtUtc;
        ReplacedCancellationReason = cancellationReason;
    }

    /// <summary>Guarda la sesión de checkout recién creada en PaymentApp. Solo aplica al camino por
    /// redirect; el cobro off-session nunca tiene URL.</summary>
    public Result AttachCheckout(Guid saaSPaymentId, string checkoutUrl, DateTime expiresAtUtc)
    {
        if (Status != PlanChangeRequestStatus.AwaitingPayment)
            return Result.Failure(
                new Error("PlanChangeRequest.InvalidTransition", $"Cannot attach a checkout from {Status}.")
            );

        SaaSPaymentId = saaSPaymentId;
        CheckoutUrl = checkoutUrl;
        CheckoutExpiresAtUtc = expiresAtUtc;
        return Result.Success();
    }

    /// <summary>¿El pago sigue abierto y se puede retomar?</summary>
    public bool HasOpenCheckout(DateTime nowUtc) =>
        Status == PlanChangeRequestStatus.AwaitingPayment && CheckoutUrl is not null && CheckoutExpiresAtUtc > nowUtc;

    /// <summary>SUB-13: pedido por redirect y sin sesión adjunta: nadie tiene la URL, nadie lo puede pagar.</summary>
    public bool IsHostedWithoutCheckout =>
        Status == PlanChangeRequestStatus.AwaitingPayment && UsesHostedCheckout && CheckoutUrl is null;

    /// <summary>PaymentApp confirmó el cobro — el caller (TenantSubscription) ya aplicó
    /// ChangePlan (y reinició el ciclo) antes de llamar esto; acá solo se cierra el
    /// request.</summary>
    public Result MarkPaymentSucceeded(Guid saaSPaymentId, DateTime nowUtc)
    {
        if (Status != PlanChangeRequestStatus.AwaitingPayment)
            return Result.Failure(new Error("PlanChangeRequest.InvalidTransition", $"Cannot apply from {Status}."));

        Status = PlanChangeRequestStatus.Applied;
        AppliedAtUtc = nowUtc;
        SaaSPaymentId = saaSPaymentId;
        return Result.Success();
    }

    /// <summary>El cobro falló — terminal, sin reintento automático (es un cargo interactivo
    /// iniciado por el usuario, no dunning en background). El plan nunca cambió, no hay nada
    /// que revertir.</summary>
    public Result MarkPaymentFailed(Guid saaSPaymentId, DateTime nowUtc)
    {
        if (Status != PlanChangeRequestStatus.AwaitingPayment)
            return Result.Failure(new Error("PlanChangeRequest.InvalidTransition", $"Cannot fail from {Status}."));

        Status = PlanChangeRequestStatus.PaymentFailed;
        FailedAtUtc = nowUtc;
        SaaSPaymentId = saaSPaymentId;
        return Result.Success();
    }

    /// <summary>Cancelación interactiva del upgrade antes de pagar. Idempotente; no revierte un Applied.</summary>
    public Result Cancel(Guid actorUserId, DateTime nowUtc, string? reason = null)
    {
        if (Status == PlanChangeRequestStatus.Applied)
            return Result.Failure(
                new Error("PlanChangeRequest.AlreadyPaid", "Cannot cancel a plan change that was already applied.")
            );

        if (
            Status
            is PlanChangeRequestStatus.Cancelled
                or PlanChangeRequestStatus.Expired
                or PlanChangeRequestStatus.PaymentFailed
        )
            return Result.Success();

        Status = PlanChangeRequestStatus.Cancelled;
        CancelledAtUtc = nowUtc;
        CancelledByUserId = actorUserId;
        CancelReason = SanitizeReason(reason);
        return Result.Success();
    }

    /// <summary>Sweeper: cierra un upgrade vencido sin cobro. Idempotente; respeta sesiones aún pagables.</summary>
    public Result Expire(DateTime nowUtc)
    {
        if (Status != PlanChangeRequestStatus.AwaitingPayment)
            return Result.Success();

        if (HasOpenCheckout(nowUtc))
            return Result.Success();

        if (CheckoutExpiresAtUtc is null || CheckoutExpiresAtUtc > nowUtc)
            return Result.Success();

        Status = PlanChangeRequestStatus.Expired;
        ExpiredAtUtc = nowUtc;
        return Result.Success();
    }

    /// <summary>SUB-13: cierra el upgrade que nunca recibió sesión. No deja ningún cobro atrás. Idempotente.</summary>
    public Result ExpireWithoutCheckout(DateTime nowUtc)
    {
        if (!IsHostedWithoutCheckout)
            return Result.Success();

        Status = PlanChangeRequestStatus.Expired;
        ExpiredAtUtc = nowUtc;
        return Result.Success();
    }

    private static string? SanitizeReason(string? reason)
    {
        if (string.IsNullOrWhiteSpace(reason))
            return null;
        var trimmed = reason.Trim();
        return trimmed.Length > 500 ? trimmed[..500] : trimmed;
    }
}

/// <summary>El descuento que lleva el cobro de un cambio de plan.</summary>
public sealed record PlanChangeDiscount(
    long Cents,
    string? Source,
    string? Label,
    // Datos del descuento para el recibo; no se guardan: viajan en el mismo pedido del cambio.
    BuildingBlocks.Contracts.Discounts.ChargeDiscountTerms? Terms = null
);
