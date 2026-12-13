using BuildingBlocks.Domain;
using BuildingBlocks.Results;
using TaxVision.PaymentClient.Domain.TenantPayments.Events;
using TaxVision.PaymentClient.Domain.ValueObjects;

namespace TaxVision.PaymentClient.Domain.TenantPayments;

/// <summary>
/// Un intento de cobro del tenant a un taxpayer (contribuyente/cliente del tenant). Único
/// por <see cref="IdempotencyKey"/>. <see cref="TaxpayerId"/> es opcional — permite guest
/// checkout vía <c>PaymentLink</c> (Fase F) sin que el taxpayer tenga cuenta.
///
/// Máquina de estados: <c>Pending → Processing → RequiresAction → Succeeded / Failed / Cancelled</c>.
/// Post-succeeded: <c>Refunded / PartiallyRefunded / ChargedBack</c>. El aggregate nunca
/// importa un SDK de provider — solo conoce <see cref="PaymentProviderCode"/> y VOs de
/// intercambio.
/// </summary>
public sealed class TenantPayment : AggregateRoot
{
    private readonly List<TenantPaymentAttempt> _attempts = [];
    private readonly List<RefundLine> _refunds = [];

    public IdempotencyKey IdempotencyKey { get; private set; } = null!;
    public Money Amount { get; private set; } = null!;
    public Guid? TaxpayerId { get; private set; }
    public PaymentPurpose Purpose { get; private set; } = null!;
    public PaymentProviderCode ProviderCode { get; private set; }
    public PaymentStatus Status { get; private set; }
    public ExternalPaymentReference? ExternalChargeReference { get; private set; }

    /// <summary>Solo se completa cuando el cobro fue vía <see cref="TenantPaymentConfigs.TenantPaymentMode.Connect"/>
    /// — el charge vive en la cuenta del tenant, no en la de la plataforma (§18.4/§19.4 del
    /// diseño), así que reconciliar/reembolsar requiere el <c>Stripe-Account</c> header
    /// reconstruido desde <c>TenantConnectAccount.StripeConnectAccountId</c>.</summary>
    public string? ProviderChargeReferenceOnConnect { get; private set; }
    public SplitPaymentBreakdown? SplitPayment { get; private set; }
    public StatementDescriptor StatementDescriptor { get; private set; } = null!;
    public string? NextActionType { get; private set; }
    public string? NextActionUrl { get; private set; }
    public string? FailureCode { get; private set; }
    public string? FailureReason { get; private set; }
    public DateTime? NextRetryAtUtc { get; private set; }
    public DateTime? PaidAtUtc { get; private set; }
    public DateTime? ChargedBackAtUtc { get; private set; }
    public bool IsLegalHeld { get; private set; }

    /// <summary>Datos del pagador (email del recibo + lo que devuelve el proveedor). PII.</summary>
    public PayerDetails Payer { get; private set; } = PayerDetails.None();

    /// <summary>Última vez que la revisión de atascados le preguntó al proveedor por este pago.</summary>
    public DateTime? LastProviderCheckAtUtc { get; private set; }

    public DateTime CreatedAtUtc { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    [UserReference(UserReferenceKind.Provenance)]
    public Guid CreatedBy { get; private set; }

    [UserReference(UserReferenceKind.Provenance)]
    public Guid UpdatedBy { get; private set; }
    public byte[] RowVersion { get; private set; } = [];

    /// <summary>Método con el que se pidió el cobro: la intención guardada antes de llamar al proveedor. Un reintento
    /// manda lo mismo y la reconciliación lo usa para buscar el cargo (PCL-8).</summary>
    public string? ChargeMethodReference { get; private set; }

    public IReadOnlyCollection<TenantPaymentAttempt> Attempts => _attempts;
    public IReadOnlyCollection<RefundLine> Refunds => _refunds;

    private TenantPayment() { }

    public static Result<TenantPayment> Create(
        Guid tenantId,
        IdempotencyKey key,
        Money amount,
        Guid? taxpayerId,
        PaymentPurpose purpose,
        PaymentProviderCode provider,
        StatementDescriptor descriptor,
        Guid actorUserId,
        DateTime nowUtc,
        string? receiptEmail = null
    )
    {
        if (tenantId == Guid.Empty)
            return Result.Failure<TenantPayment>(new Error("TenantPayment.InvalidTenant", "TenantId is required."));

        if (amount.AmountCents <= 0)
            return Result.Failure<TenantPayment>(
                new Error("TenantPayment.InvalidAmount", "Amount must be greater than zero.")
            );

        var payment = new TenantPayment
        {
            IdempotencyKey = key,
            Amount = amount,
            TaxpayerId = taxpayerId,
            Purpose = purpose,
            ProviderCode = provider,
            Status = PaymentStatus.Pending,
            StatementDescriptor = descriptor,
            CreatedAtUtc = nowUtc,
            UpdatedAtUtc = nowUtc,
            CreatedBy = actorUserId,
            UpdatedBy = actorUserId,
            Payer = PayerDetails.FromReceiptEmail(receiptEmail),
        };
        payment.SetTenant(tenantId);
        return Result.Success(payment);
    }

    /// <summary>Un pago cuyo monto quedó en cero tras aplicar un descuento (p.ej. un código de
    /// Growth al 100%) no representa un intento de cobro — no hay nada que un provider como
    /// Stripe pueda o deba procesar (un <c>PaymentIntent</c> de $0 es inválido para su API). Este
    /// factory nace directo en <see cref="PaymentStatus.Succeeded"/>, saltándose
    /// Pending→Processing, para dejar constancia auditable de "nada que cobrar" sin llamar al
    /// provider. <see cref="Create"/> mantiene su invariante de que Amount debe ser positivo
    /// porque ese método sí representa un intento de cobro real.</summary>
    public static Result<TenantPayment> CreateAlreadySucceeded(
        Guid tenantId,
        IdempotencyKey key,
        Money amount,
        Guid? taxpayerId,
        PaymentPurpose purpose,
        PaymentProviderCode provider,
        StatementDescriptor descriptor,
        Guid actorUserId,
        DateTime nowUtc,
        string? receiptEmail = null
    )
    {
        if (tenantId == Guid.Empty)
            return Result.Failure<TenantPayment>(new Error("TenantPayment.InvalidTenant", "TenantId is required."));

        if (amount.AmountCents != 0)
            return Result.Failure<TenantPayment>(
                new Error(
                    "TenantPayment.NotZeroAmount",
                    "CreateAlreadySucceeded is only for payments with a zero amount."
                )
            );

        var payment = new TenantPayment
        {
            IdempotencyKey = key,
            Amount = amount,
            TaxpayerId = taxpayerId,
            Purpose = purpose,
            ProviderCode = provider,
            Status = PaymentStatus.Succeeded,
            StatementDescriptor = descriptor,
            PaidAtUtc = nowUtc,
            CreatedAtUtc = nowUtc,
            UpdatedAtUtc = nowUtc,
            CreatedBy = actorUserId,
            UpdatedBy = actorUserId,
            Payer = PayerDetails.FromReceiptEmail(receiptEmail),
        };
        payment.SetTenant(tenantId);
        payment.AddDomainEvent(new TenantPaymentSucceededDomainEvent(tenantId, payment.Id, nowUtc));
        return Result.Success(payment);
    }

    /// <summary>Deja en la fila lo que se va a cobrar, antes de llamar al proveedor. <paramref name="split"/> solo en
    /// un cobro Connect.</summary>
    public Result PlanCharge(string paymentMethodReference, SplitPaymentBreakdown? split, DateTime nowUtc)
    {
        if (Status != PaymentStatus.Pending)
            return Result.Failure(new Error("TenantPayment.InvalidTransition", $"Cannot plan a charge from {Status}."));

        if (string.IsNullOrWhiteSpace(paymentMethodReference))
            return Result.Failure(
                new Error("TenantPayment.InvalidPaymentMethod", "PaymentMethodReference is required.")
            );

        if (split is not null && split.TenantAmountCents + split.PlatformFeeAmountCents != Amount.AmountCents)
            return Result.Failure(
                new Error("TenantPayment.SplitMismatch", "Split total must equal the payment amount.")
            );

        ChargeMethodReference = paymentMethodReference;
        SplitPayment = split;
        UpdatedAtUtc = nowUtc;
        return Result.Success();
    }

    public Result MarkProcessing(
        ExternalPaymentReference reference,
        string? providerResponseCode,
        string? providerResponseBody,
        Guid actorUserId,
        DateTime nowUtc
    )
    {
        if (Status != PaymentStatus.Pending)
            return Result.Failure(
                new Error("TenantPayment.InvalidTransition", $"Cannot mark processing from {Status}.")
            );

        ExternalChargeReference = reference;
        Status = PaymentStatus.Processing;
        _attempts.Add(
            TenantPaymentAttempt.Record(
                Id,
                TenantId,
                _attempts.Count + 1,
                providerResponseCode,
                providerResponseBody,
                nowUtc
            )
        );
        Touch(actorUserId, nowUtc);
        return Result.Success();
    }

    /// <summary>Equivalente de <see cref="MarkProcessing"/> para un cobro hecho vía
    /// <see cref="TenantPaymentConfigs.TenantPaymentMode.Connect"/> — puebla
    /// <see cref="ProviderChargeReferenceOnConnect"/> y <see cref="SplitPayment"/> en vez de
    /// <see cref="ExternalChargeReference"/>. Hace cumplir el invariante §21.2.6: el split
    /// (tenant + platform fee) debe sumar exactamente <see cref="Amount"/>.</summary>
    public Result MarkProcessingViaConnect(
        string providerChargeReferenceOnConnect,
        SplitPaymentBreakdown split,
        string? providerResponseCode,
        string? providerResponseBody,
        Guid actorUserId,
        DateTime nowUtc
    )
    {
        if (Status != PaymentStatus.Pending)
            return Result.Failure(
                new Error("TenantPayment.InvalidTransition", $"Cannot mark processing from {Status}.")
            );

        if (string.IsNullOrWhiteSpace(providerChargeReferenceOnConnect))
            return Result.Failure(
                new Error("TenantPayment.InvalidReference", "ProviderChargeReferenceOnConnect is required.")
            );

        if (split.TenantAmountCents + split.PlatformFeeAmountCents != Amount.AmountCents)
            return Result.Failure(
                new Error("TenantPayment.SplitMismatch", "Split total must equal the payment amount.")
            );

        ProviderChargeReferenceOnConnect = providerChargeReferenceOnConnect;
        SplitPayment = split;
        Status = PaymentStatus.Processing;
        _attempts.Add(
            TenantPaymentAttempt.Record(
                Id,
                TenantId,
                _attempts.Count + 1,
                providerResponseCode,
                providerResponseBody,
                nowUtc
            )
        );
        Touch(actorUserId, nowUtc);
        return Result.Success();
    }

    public Result MarkRequiresAction(string nextActionType, string nextActionUrl, Guid actorUserId, DateTime nowUtc)
    {
        if (Status is not (PaymentStatus.Pending or PaymentStatus.Processing))
            return Result.Failure(
                new Error("TenantPayment.InvalidTransition", $"Cannot require action from {Status}.")
            );

        if (string.IsNullOrWhiteSpace(nextActionType))
            return Result.Failure(new Error("TenantPayment.InvalidNextAction", "NextActionType is required."));

        Status = PaymentStatus.RequiresAction;
        NextActionType = nextActionType;
        NextActionUrl = nextActionUrl;
        Touch(actorUserId, nowUtc);
        return Result.Success();
    }

    public Result MarkSucceeded(DateTime paidAtUtc, Guid actorUserId)
    {
        if (Status is not (PaymentStatus.Processing or PaymentStatus.RequiresAction))
            return Result.Failure(
                new Error("TenantPayment.InvalidTransition", $"Cannot mark succeeded from {Status}.")
            );

        Status = PaymentStatus.Succeeded;
        PaidAtUtc = paidAtUtc;
        NextActionType = null;
        NextActionUrl = null;
        Touch(actorUserId, paidAtUtc);
        AddDomainEvent(new TenantPaymentSucceededDomainEvent(TenantId, Id, paidAtUtc));
        return Result.Success();
    }

    public Result MarkFailed(
        string failureCode,
        string failureReason,
        bool willRetry,
        DateTime? nextRetryAtUtc,
        Guid actorUserId,
        DateTime nowUtc
    )
    {
        if (
            Status
            is PaymentStatus.Succeeded
                or PaymentStatus.Refunded
                or PaymentStatus.PartiallyRefunded
                or PaymentStatus.Cancelled
                or PaymentStatus.ChargedBack
        )
            return Result.Failure(new Error("TenantPayment.InvalidTransition", $"Cannot mark failed from {Status}."));

        if (string.IsNullOrWhiteSpace(failureCode))
            return Result.Failure(new Error("TenantPayment.InvalidFailureCode", "FailureCode is required."));

        // El reparto planeado no llegó a cobrarse.
        if (Status == PaymentStatus.Pending)
            SplitPayment = null;

        Status = PaymentStatus.Failed;
        FailureCode = failureCode;
        FailureReason = failureReason;
        NextRetryAtUtc = willRetry ? nextRetryAtUtc : null;
        NextActionType = null;
        NextActionUrl = null;
        Touch(actorUserId, nowUtc);
        return Result.Success();
    }

    public Result PrepareForRetry(Guid actorUserId, DateTime nowUtc)
    {
        if (Status != PaymentStatus.Failed)
            return Result.Failure(new Error("TenantPayment.InvalidTransition", $"Cannot retry from {Status}."));

        if (NextRetryAtUtc is null)
            return Result.Failure(new Error("TenantPayment.NoRetryScheduled", "This payment has no retry scheduled."));

        if (nowUtc < NextRetryAtUtc)
            return Result.Failure(
                new Error("TenantPayment.RetryNotDue", "The scheduled retry time has not arrived yet.")
            );

        Status = PaymentStatus.Pending;
        FailureCode = null;
        FailureReason = null;
        NextRetryAtUtc = null;
        Touch(actorUserId, nowUtc);
        return Result.Success();
    }

    public const string AbandonedAttemptReason = "abandoned-3ds-ttl";

    /// <summary>Verificación (3DS) sin cambios hace al menos <paramref name="ttl"/>.</summary>
    public bool IsAbandoned(TimeSpan ttl, DateTime nowUtc) =>
        Status == PaymentStatus.RequiresAction && UpdatedAtUtc <= nowUtc - ttl;

    /// <summary>Cierra un 3DS abandonado (D-PCL-1) tras <paramref name="ttl"/> sin cambios. El cobro ya se
    /// canceló en el proveedor; lo cierra el sistema, no un admin.</summary>
    public Result CancelAbandoned(TimeSpan ttl, DateTime nowUtc)
    {
        if (Status != PaymentStatus.RequiresAction)
            return Result.Failure(
                new Error("TenantPayment.InvalidTransition", $"Cannot close an abandoned attempt from {Status}.")
            );

        if (!IsAbandoned(ttl, nowUtc))
            return Result.Failure(
                new Error("TenantPayment.AttemptNotAbandoned", "The verification has not been abandoned long enough.")
            );

        return CancelByAdmin(AbandonedAttemptReason, Guid.Empty, nowUtc);
    }

    public Result CancelByAdmin(string reason, Guid actorUserId, DateTime nowUtc)
    {
        if (IsLegalHeld)
            return Result.Failure(
                new Error("Payment.LegalHeld", "Payment is under legal hold and cannot be cancelled.")
            );

        if (
            Status
            is not (
                PaymentStatus.Pending
                or PaymentStatus.Processing
                or PaymentStatus.RequiresAction
                or PaymentStatus.Failed
            )
        )
            return Result.Failure(new Error("TenantPayment.InvalidTransition", $"Cannot cancel from {Status}."));

        if (string.IsNullOrWhiteSpace(reason))
            return Result.Failure(new Error("TenantPayment.InvalidReason", "Reason is required."));

        Status = PaymentStatus.Cancelled;
        FailureReason = reason;
        Touch(actorUserId, nowUtc);
        return Result.Success();
    }

    public Result RefundPartial(Money refundAmount, string reason, Guid actorUserId, DateTime nowUtc)
    {
        if (IsLegalHeld)
            return Result.Failure(
                new Error("Payment.LegalHeld", "Payment is under legal hold and cannot be refunded.")
            );

        if (Status is not (PaymentStatus.Succeeded or PaymentStatus.PartiallyRefunded))
            return Result.Failure(new Error("TenantPayment.InvalidTransition", $"Cannot refund from {Status}."));

        if (refundAmount.Currency != Amount.Currency)
            return Result.Failure(
                new Error("TenantPayment.CurrencyMismatch", "Refund currency must match the original payment currency.")
            );

        if (string.IsNullOrWhiteSpace(reason))
            return Result.Failure(new Error("TenantPayment.InvalidReason", "Reason is required."));

        var totalRefunded = SumOfRefunds();
        if (totalRefunded + refundAmount.AmountCents > Amount.AmountCents)
            return Result.Failure(
                new Error("TenantPayment.RefundExceedsPrincipal", "Refund amount exceeds the original payment amount.")
            );

        _refunds.Add(RefundLine.Create(Id, TenantId, refundAmount, reason, actorUserId, nowUtc));

        Status =
            totalRefunded + refundAmount.AmountCents == Amount.AmountCents
                ? PaymentStatus.Refunded
                : PaymentStatus.PartiallyRefunded;
        Touch(actorUserId, nowUtc);
        // PW-13: quien cobró (Billing) descuenta lo devuelto.
        AddDomainEvent(
            new TenantPaymentReversedDomainEvent(
                TenantId,
                Id,
                TenantPaymentReversedDomainEvent.RefundKind,
                totalRefunded + refundAmount.AmountCents,
                nowUtc
            )
        );
        return Result.Success();
    }

    public Result RefundFull(string reason, Guid actorUserId, DateTime nowUtc)
    {
        var remaining = Amount.Subtract(Money.Create(SumOfRefunds(), Amount.Currency).Value);
        if (remaining.IsFailure)
            return Result.Failure(remaining.Error);

        return RefundPartial(remaining.Value, reason, actorUserId, nowUtc);
    }

    public Result MarkChargedBack(DateTime chargedBackAtUtc, string reason, Guid actorUserId)
    {
        if (Status is not (PaymentStatus.Succeeded or PaymentStatus.PartiallyRefunded))
            return Result.Failure(
                new Error("TenantPayment.InvalidTransition", $"Cannot mark charged back from {Status}.")
            );

        if (string.IsNullOrWhiteSpace(reason))
            return Result.Failure(new Error("TenantPayment.InvalidReason", "Reason is required."));

        Status = PaymentStatus.ChargedBack;
        ChargedBackAtUtc = chargedBackAtUtc;
        FailureReason = reason;
        Touch(actorUserId, chargedBackAtUtc);
        // PW-13: la disputa retira el monto completo del pago.
        AddDomainEvent(
            new TenantPaymentReversedDomainEvent(
                TenantId,
                Id,
                TenantPaymentReversedDomainEvent.ChargebackKind,
                Amount.AmountCents,
                chargedBackAtUtc
            )
        );
        return Result.Success();
    }

    /// <summary>Registra lo que el proveedor devolvió del pagador tras el cobro. Nunca falla, a propósito: son datos
    /// cosméticos y no deben tumbar un cobro ya hecho. Un dato inválido se descarta y se conserva el anterior.</summary>
    public void RecordProviderPayerDetails(
        string? payerName,
        string? payerEmail,
        string? cardBrand,
        string? cardLast4
    ) => Payer = Payer.WithProviderData(payerName, payerEmail, cardBrand, cardLast4);

    /// <summary>Anota que se consultó al proveedor (resuelva o no). Nunca falla, a propósito, y no toca
    /// <see cref="UpdatedAtUtc"/>: el pago sigue igual de atascado; solo rota la cola de la revisión.</summary>
    public void RecordProviderCheck(DateTime checkedAtUtc) => LastProviderCheckAtUtc = checkedAtUtc;

    /// <summary>Aún esperando que el proveedor confirme (lo que revisa el job de atascados).</summary>
    public bool IsAwaitingProviderConfirmation => Status is PaymentStatus.Processing or PaymentStatus.RequiresAction;

    /// <summary>Coloca o levanta el legal hold. Es una acción humana: exige actor y, si el valor no cambia, no hace nada.</summary>
    public Result SetLegalHold(bool isLegalHeld, Guid actorUserId, DateTime nowUtc)
    {
        if (actorUserId == Guid.Empty)
            return Result.Failure(
                new Error("TenantPayment.ActorRequired", "An actor is required to change a legal hold.")
            );

        if (IsLegalHeld == isLegalHeld)
            return Result.Success();

        IsLegalHeld = isLegalHeld;
        Touch(actorUserId, nowUtc);
        return Result.Success();
    }

    private long SumOfRefunds()
    {
        long total = 0;
        foreach (var line in _refunds)
            total += line.Amount.AmountCents;
        return total;
    }

    private void Touch(Guid actorUserId, DateTime nowUtc)
    {
        UpdatedAtUtc = nowUtc;
        UpdatedBy = actorUserId;
    }
}
