using BuildingBlocks.Domain;
using BuildingBlocks.Results;
using TaxVision.PaymentClient.Domain.TenantPayments;
using TaxVision.PaymentClient.Domain.ValueObjects;

namespace TaxVision.PaymentClient.Domain.PaymentLinks;

/// <summary>
/// URL mágico de pago: el tenant lo genera con un monto y una expiración, se lo manda al
/// taxpayer (email/QR), y el taxpayer paga sin necesitar cuenta ni JWT — el
/// token (guardado solo como <see cref="TokenHash"/>) es la única prueba de posesión (§32.2 "checkout" del diseño).
///
/// <see cref="RelatedTenantPaymentId"/> se completa en <see cref="AttachPaymentAttempt"/> tan
/// pronto se crea un <c>TenantPayment</c> para un intento de canje — antes de saber si el
/// cobro va a terminar en éxito. Esto permite que un cobro que queda en <c>RequiresAction</c>
/// (3DS) se resuelva más tarde vía webhook y aun así encuentre el link que lo originó.
/// </summary>
public sealed class PaymentLink : TenantEntity
{
    public Guid? TaxpayerId { get; private set; }
    public Money Amount { get; private set; } = null!;
    public PaymentPurpose Purpose { get; private set; } = null!;

    // PW-12: solo la huella del token llega a la base.
    public string TokenHash { get; private set; } = null!;

    /// <summary>Token recién emitido (al crear o rotar); no se guarda y no existe en un enlace leído de la base.</summary>
    public PaymentLinkToken? IssuedToken { get; private set; }
    public PaymentLinkStatus Status { get; private set; }
    public DateTime ExpiresAtUtc { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime? UsedAtUtc { get; private set; }
    public Guid? RelatedTenantPaymentId { get; private set; }

    [UserReference(UserReferenceKind.Provenance)]
    public Guid CreatedBy { get; private set; }
    public int FailedRedemptionAttempts { get; private set; }

    // Cuándo falló el último intento: el tope por factura cuenta por esta fecha.
    public DateTime? LastFailedAttemptAtUtc { get; private set; }

    /// <summary>Número del intento de canje vigente; fija la clave de idempotencia del cobro.</summary>
    public int AttemptSequence { get; private set; }
    public byte[] RowVersion { get; private set; } = [];

    private PaymentLink() { }

    public static Result<PaymentLink> Create(
        Guid tenantId,
        Guid? taxpayerId,
        Money amount,
        PaymentPurpose purpose,
        PaymentLinkToken token,
        TimeSpan expiration,
        Guid actorUserId,
        DateTime nowUtc
    )
    {
        if (tenantId == Guid.Empty)
            return Result.Failure<PaymentLink>(new Error("PaymentLink.InvalidTenant", "TenantId is required."));

        if (amount.AmountCents <= 0)
            return Result.Failure<PaymentLink>(
                new Error("PaymentLink.InvalidAmount", "Amount must be greater than zero.")
            );

        if (expiration <= TimeSpan.Zero || expiration > TimeSpan.FromDays(30))
            return Result.Failure<PaymentLink>(
                new Error("PaymentLink.InvalidExpiration", "Expiration must be between 1 second and 30 days.")
            );

        var link = new PaymentLink
        {
            TaxpayerId = taxpayerId,
            Amount = amount,
            Purpose = purpose,
            TokenHash = token.Hash,
            IssuedToken = token,
            Status = PaymentLinkStatus.Active,
            ExpiresAtUtc = nowUtc.Add(expiration),
            CreatedAtUtc = nowUtc,
            CreatedBy = actorUserId,
        };
        link.SetTenant(tenantId);
        return Result.Success(link);
    }

    /// <summary>Un link vencido (aunque su fila siga en <c>Active</c> porque el job de
    /// expiración todavía no corrió) nunca es redimible — el chequeo de tiempo es la fuente
    /// de verdad, no solo el status persistido.</summary>
    public bool IsRedeemable(DateTime nowUtc) => Status == PaymentLinkStatus.Active && nowUtc < ExpiresAtUtc;

    /// <summary>PW-12: la URL estable reusa el enlace con un token nuevo (el anterior deja de servir), porque el
    /// token guardado es solo una huella. Conserva intentos y contador.</summary>
    public Result RotateToken(PaymentLinkToken token, DateTime nowUtc)
    {
        if (!IsRedeemable(nowUtc))
            return Result.Failure(NotRedeemableError);

        TokenHash = token.Hash;
        IssuedToken = token;
        return Result.Success();
    }

    public static readonly Error RedemptionThrottledError = new(
        "PaymentLink.RedemptionThrottled",
        "Too many failed redemption attempts; this link has been blocked."
    );

    public static readonly Error NotRedeemableError = new("PaymentLink.NotRedeemable", "This link cannot be redeemed.");

    /// <summary>La oficina no puede cobrar (suspendida, cerrada o sin plan). Genérico: no revela el motivo al pagador.</summary>
    public static readonly Error OfficeUnavailableError = new(
        "PaymentLink.OfficeUnavailable",
        "This payment can't be completed right now. Please contact the office."
    );

    /// <summary>El token es la única prueba de posesión (§32.2): un link bloqueado por intentos fallidos lo dice, para
    /// que no se sigan probando tarjetas (§41.4/K.1).</summary>
    public Result EnsureRedeemable(DateTime nowUtc)
    {
        if (
            Status != PaymentLinkStatus.Active
            && FailedRedemptionAttempts >= PaymentLinkAttemptPolicy.MaxRedemptionAttemptsPerLink
        )
            return Result.Failure(RedemptionThrottledError);

        return IsRedeemable(nowUtc) ? Result.Success() : Result.Failure(NotRedeemableError);
    }

    /// <summary>Un intento vivo o ya cobrado bloquea uno nuevo (evita el doble cobro).
    /// <paramref name="currentAttemptStatus"/> es el estado del pago en <see cref="RelatedTenantPaymentId"/>.</summary>
    public Result AttachPaymentAttempt(Guid tenantPaymentId, PaymentStatus? currentAttemptStatus, DateTime nowUtc)
    {
        if (!IsRedeemable(nowUtc))
            return Result.Failure(
                new Error("PaymentLink.NotRedeemable", $"Cannot attach a payment attempt while link is {Status}.")
            );

        if (currentAttemptStatus is PaymentStatus.Pending or PaymentStatus.Processing or PaymentStatus.RequiresAction)
            return Result.Failure(AttemptInProgressError);

        if (currentAttemptStatus is PaymentStatus.Succeeded or PaymentStatus.PartiallyRefunded)
            return Result.Failure(new Error("PaymentLink.AlreadyPaid", "This link has already been paid."));

        AttemptSequence++;
        RelatedTenantPaymentId = tenantPaymentId;
        return Result.Success();
    }

    public static readonly Error AttemptInProgressError = new(
        "PaymentLink.AttemptInProgress",
        "Your payment is already being processed. Refresh the page."
    );

    public Result MarkAsUsed(DateTime nowUtc)
    {
        if (Status != PaymentLinkStatus.Active)
            return Result.Failure(new Error("PaymentLink.InvalidTransition", $"Cannot mark used from {Status}."));

        if (RelatedTenantPaymentId is null)
            return Result.Failure(
                new Error("PaymentLink.NoPaymentAttempt", "No payment attempt is attached to this link.")
            );

        Status = PaymentLinkStatus.Used;
        UsedAtUtc = nowUtc;
        return Result.Success();
    }

    public static readonly Error ClosedBeforePaymentError = new(
        "PaymentLink.ClosedBeforePayment",
        "The link was revoked before its payment was confirmed."
    );

    /// <summary>Cierra el link con el pago confirmado más tarde (webhook o reconciliación). Un link vencido
    /// también se marca usado; uno revocado queda revocado (lo decide Billing).</summary>
    public Result CompleteWithAttempt(Guid tenantPaymentId, DateTime nowUtc)
    {
        if (RelatedTenantPaymentId != tenantPaymentId)
            return Result.Failure(
                new Error("PaymentLink.NoPaymentAttempt", "The payment is not the current attempt of this link.")
            );

        if (Status == PaymentLinkStatus.Revoked)
            return Result.Failure(ClosedBeforePaymentError);

        if (Status is not (PaymentLinkStatus.Active or PaymentLinkStatus.Expired))
            return Result.Failure(new Error("PaymentLink.InvalidTransition", $"Cannot complete from {Status}."));

        Status = PaymentLinkStatus.Used;
        UsedAtUtc = nowUtc;
        return Result.Success();
    }

    public Result Revoke(string reason, DateTime nowUtc)
    {
        if (Status != PaymentLinkStatus.Active)
            return Result.Failure(new Error("PaymentLink.InvalidTransition", $"Cannot revoke from {Status}."));

        if (string.IsNullOrWhiteSpace(reason))
            return Result.Failure(new Error("PaymentLink.InvalidReason", "Reason is required."));

        Status = PaymentLinkStatus.Revoked;
        return Result.Success();
    }

    public Result Expire(DateTime nowUtc)
    {
        if (Status != PaymentLinkStatus.Active)
            return Result.Failure(new Error("PaymentLink.InvalidTransition", $"Cannot expire from {Status}."));

        Status = PaymentLinkStatus.Expired;
        return Result.Success();
    }

    /// <summary>Cuenta un intento de canje fallido (tarjeta declinada, error del provider) y
    /// revoca el link automáticamente al llegar a
    /// <see cref="PaymentLinkAttemptPolicy.MaxRedemptionAttemptsPerLink"/> — sin este freno el
    /// token del link (única prueba de posesión) permitiría probar tarjetas sin límite contra
    /// el monto fijado. No-op si el link ya no está Active.</summary>
    public void MarkBlockedAfterExcessiveFailures(DateTime nowUtc)
    {
        if (Status != PaymentLinkStatus.Active)
            return;

        FailedRedemptionAttempts++;
        LastFailedAttemptAtUtc = nowUtc;
        if (FailedRedemptionAttempts >= PaymentLinkAttemptPolicy.MaxRedemptionAttemptsPerLink)
            Status = PaymentLinkStatus.Revoked;
    }
}
