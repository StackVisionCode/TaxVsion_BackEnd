using BuildingBlocks.Domain;
using BuildingBlocks.Results;
using TaxVision.Subscription.Domain.Pricing;
using TaxVision.Subscription.Domain.Renewals;
using TaxVision.Subscription.Domain.ValueObjects;

namespace TaxVision.Subscription.Domain.Seats;

/// <summary>
/// Licencia individual con identidad propia, independiente de <see cref="Subscriptions.TenantSubscription"/>.
/// Un seat tiene su propio ciclo de facturación, su propio estado y su propia renovación.
/// </summary>
public sealed class SubscriptionSeat : TenantEntity, IPricedHolding
{
    private readonly List<SubscriptionSeatRenewal> _renewals = [];

    public SeatType Type { get; private set; }
    public SeatStatus Status { get; private set; }
    public SeatSourceType SourceType { get; private set; }
    public Guid? SourceReferenceId { get; private set; }
    public DateTime PurchasedAtUtc { get; private set; }
    public DateTime? CurrentPeriodStartUtc { get; private set; }
    public DateTime? CurrentPeriodEndUtc { get; private set; }
    public DateTime? NextRenewalAtUtc { get; private set; }
    public bool AutoRenew { get; private set; }
    public BillingCycle BillingCycle { get; private set; }
    public Money UnitPrice { get; private set; } = null!;
    public DateTime? CancelledAtUtc { get; private set; }
    public DateTime? SuspendedAtUtc { get; private set; }
    public DateTime? ExpiredAtUtc { get; private set; }
    public string? CancellationReason { get; private set; }
    public string? SuspensionReason { get; private set; }

    /// <summary>PRC-02: la edición comprada y sus dos precios. Al cambiar de ciclo se usa el otro.</summary>
    public Guid? PriceEditionId { get; private set; }
    public decimal? ContractedMonthlyAmount { get; private set; }
    public decimal? ContractedYearlyAmount { get; private set; }

    /// <summary>PRC-01: precio agendado por una migración; entra en la primera renovación desde esa fecha.</summary>
    public Guid? ScheduledPriceEditionId { get; private set; }
    public decimal? ScheduledMonthlyAmount { get; private set; }
    public decimal? ScheduledYearlyAmount { get; private set; }
    public DateTime? ScheduledPriceAtUtc { get; private set; }
    public Guid? ScheduledPriceMigrationId { get; private set; }

    public DateTime CreatedAtUtc { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    [UserReference(UserReferenceKind.Provenance)]
    public Guid CreatedBy { get; private set; }

    [UserReference(UserReferenceKind.Provenance)]
    public Guid UpdatedBy { get; private set; }

    /// <summary>Token de concurrencia: dos eventos de pago, el job y el usuario no se pisan el estado.</summary>
    public byte[] RowVersion { get; private set; } = [];

    public IReadOnlyCollection<SubscriptionSeatRenewal> Renewals => _renewals;

    public ContractedPrice ContractedPrice =>
        new(PriceEditionId, Amount(ContractedMonthlyAmount), Amount(ContractedYearlyAmount));

    public ContractedPrice? ScheduledPrice =>
        ScheduledPriceAtUtc is null
            ? null
            : new(ScheduledPriceEditionId, Amount(ScheduledMonthlyAmount), Amount(ScheduledYearlyAmount));

    int IPricedHolding.Units => 1;

    DateTime? IPricedHolding.PaidThroughUtc => CurrentPeriodEndUtc;

    public bool IsLive => Status is SeatStatus.Active or SeatStatus.PastDue;

    private SubscriptionSeat() { }

    public static Result<SubscriptionSeat> Purchase(
        Guid tenantId,
        SeatType type,
        SeatSourceType sourceType,
        Guid? sourceReferenceId,
        Money unitPrice,
        BillingCycle billingCycle,
        bool autoRenew,
        Guid actorUserId,
        DateTime nowUtc,
        Guid? id = null,
        ContractedPrice? contracted = null
    )
    {
        if (tenantId == Guid.Empty)
            return Result.Failure<SubscriptionSeat>(new Error("Seat.InvalidTenant", "TenantId is required."));

        // Copia propia del precio: Money es un owned type, y EF Core no puede compartir una instancia entre
        // filas — comprar varios asientos de una pasaba el MISMO objeto a todos, EF lo rastreaba una sola vez
        // y los demás se insertaban con UnitPriceAmount NULL. Se copia acá para que ningún llamador pueda
        // equivocarse: el precio no cambia, pero la instancia sí es de este asiento.
        var price = Money.Create(unitPrice.Amount, unitPrice.Currency);
        if (price.IsFailure)
            return Result.Failure<SubscriptionSeat>(price.Error);

        var seat = new SubscriptionSeat
        {
            Type = type,
            Status = SeatStatus.Available,
            SourceType = sourceType,
            SourceReferenceId = sourceReferenceId,
            PurchasedAtUtc = nowUtc,
            AutoRenew = autoRenew,
            BillingCycle = billingCycle,
            UnitPrice = price.Value,
            CreatedAtUtc = nowUtc,
            UpdatedAtUtc = nowUtc,
            CreatedBy = actorUserId,
            UpdatedBy = actorUserId,
        };
        seat.Id = id ?? seat.Id;
        seat.SetTenant(tenantId);
        if (contracted is not null)
            seat.RecordContractedPrice(contracted.WithPaid(billingCycle, price.Value));
        return Result.Success(seat);
    }

    public Result Activate(DateTime periodStartUtc, DateTime periodEndUtc, Guid actorUserId, DateTime nowUtc)
    {
        if (!IsOneOf(Status, SeatStatus.Available, SeatStatus.PastDue))
            return Result.Failure(new Error("Seat.InvalidTransition", $"Cannot activate from {Status}."));

        if (periodEndUtc <= periodStartUtc)
            return Result.Failure(new Error("Seat.InvalidPeriod", "Period end must be after period start."));

        Status = SeatStatus.Active;
        CurrentPeriodStartUtc = periodStartUtc;
        CurrentPeriodEndUtc = periodEndUtc;
        NextRenewalAtUtc = periodEndUtc;
        Touch(actorUserId, nowUtc);
        return Result.Success();
    }

    /// <summary>Hay una renovación o reactivación pedida o en cobro: cambiar el período ahora la pisaría.</summary>
    public bool HasRenewalInProgress =>
        _renewals.Any(renewal =>
            renewal.Status is RenewalStatus.Scheduled or RenewalStatus.Processing or RenewalStatus.RetryScheduled
        );

    /// <summary>
    /// Cambio de ciclo de la suscripción: el asiento pasa al ciclo nuevo, a su precio vigente y al mismo período que
    /// la base. Solo un asiento activo y sin renovación en curso.
    /// </summary>
    public Result SwitchCycle(
        BillingCycle billingCycle,
        Money unitPrice,
        DateTime periodStartUtc,
        DateTime periodEndUtc,
        Guid actorUserId,
        DateTime nowUtc
    )
    {
        if (Status != SeatStatus.Active)
            return Result.Failure(
                new Error("Seat.CycleSwitchNotActive", "Only an active seat can change its billing cycle.")
            );

        if (HasRenewalInProgress)
            return Result.Failure(new Error("Seat.RenewalInProgress", "The seat is finishing a renewal."));

        if (periodEndUtc <= periodStartUtc)
            return Result.Failure(new Error("Seat.InvalidPeriod", "The period end must be after its start."));

        BillingCycle = billingCycle;
        // Copia propia: Money es owned type y EF no comparte una instancia entre filas.
        UnitPrice = Money.Create(unitPrice.Amount, unitPrice.Currency).Value;
        CurrentPeriodStartUtc = periodStartUtc;
        CurrentPeriodEndUtc = periodEndUtc;
        NextRenewalAtUtc = periodEndUtc;
        Touch(actorUserId, nowUtc);
        return Result.Success();
    }

    /// <summary>
    /// Paso a otro ciclo al fin del período (p. ej. anual → mensual): toma el ciclo y el precio vigente para su próxima
    /// renovación. No mueve el período: lo que ya pagó sigue vigente hasta su fin.
    /// </summary>
    public Result RepriceForNextRenewal(BillingCycle billingCycle, Money unitPrice, Guid actorUserId, DateTime nowUtc)
    {
        if (HasRenewalInProgress)
            return Result.Failure(new Error("Seat.RenewalInProgress", "The seat is finishing a renewal."));

        BillingCycle = billingCycle;
        // Copia propia: Money es owned type y EF no comparte una instancia entre filas.
        UnitPrice = Money.Create(unitPrice.Amount, unitPrice.Currency).Value;
        Touch(actorUserId, nowUtc);
        return Result.Success();
    }

    public Result MarkPastDueBecauseRenewalFailed(string failureCode, Guid actorUserId, DateTime nowUtc)
    {
        if (Status != SeatStatus.Active)
            return Result.Failure(new Error("Seat.InvalidTransition", $"Cannot mark past due from {Status}."));

        if (string.IsNullOrWhiteSpace(failureCode))
            return Result.Failure(new Error("Seat.InvalidFailureCode", "FailureCode is required."));

        Status = SeatStatus.PastDue;
        Touch(actorUserId, nowUtc);
        return Result.Success();
    }

    public Result RecoverFromPastDue(Guid actorUserId, DateTime nowUtc)
    {
        if (Status != SeatStatus.PastDue)
            return Result.Failure(new Error("Seat.InvalidTransition", $"Cannot recover from {Status}."));

        Status = SeatStatus.Active;
        Touch(actorUserId, nowUtc);
        return Result.Success();
    }

    /// <summary>Al agotarse los reintentos de cobro (PastDue), se suspende de una.</summary>
    public Result SuspendAfterRetriesExhausted(Guid actorUserId, DateTime nowUtc)
    {
        if (Status != SeatStatus.PastDue)
            return Result.Failure(new Error("Seat.InvalidTransition", $"Cannot suspend from {Status}."));

        Status = SeatStatus.Suspended;
        SuspendedAtUtc = nowUtc;
        SuspensionReason = "RenewalFailed";
        Touch(actorUserId, nowUtc);
        return Result.Success();
    }

    public Result SuspendForPolicyViolation(string reason, Guid actorUserId, DateTime nowUtc)
    {
        if (!IsOneOf(Status, SeatStatus.Available, SeatStatus.Active, SeatStatus.PastDue))
            return Result.Failure(new Error("Seat.InvalidTransition", $"Cannot suspend from {Status}."));

        if (string.IsNullOrWhiteSpace(reason))
            return Result.Failure(new Error("Seat.InvalidReason", "Reason is required."));

        Status = SeatStatus.Suspended;
        SuspendedAtUtc = nowUtc;
        SuspensionReason = reason.Length > 500 ? reason[..500] : reason;
        Touch(actorUserId, nowUtc);
        return Result.Success();
    }

    /// <summary>Recupera un seat Suspended O PastDue tras pago del admin: queda Active con un período nuevo
    /// (start = ahora, end = ahora + ciclo). PastDue se admite porque el admin paga antes de agotarse los
    /// reintentos — recuperamos el cupo sin esperar a que el dunning lo baje a Suspended.</summary>
    public Result ReactivateAfterAdminReview(
        DateTime periodStartUtc,
        DateTime periodEndUtc,
        Guid actorUserId,
        DateTime nowUtc
    )
    {
        if (Status != SeatStatus.Suspended && Status != SeatStatus.PastDue)
            return Result.Failure(new Error("Seat.InvalidTransition", $"Cannot reactivate from {Status}."));

        if (periodEndUtc <= periodStartUtc)
            return Result.Failure(new Error("Seat.InvalidPeriod", "Period end must be after period start."));

        Status = SeatStatus.Active;
        SuspendedAtUtc = null;
        SuspensionReason = null;
        CurrentPeriodStartUtc = periodStartUtc;
        CurrentPeriodEndUtc = periodEndUtc;
        NextRenewalAtUtc = periodEndUtc;
        Touch(actorUserId, nowUtc);
        return Result.Success();
    }

    public Result ExpireAfterSuspensionTimeout(Guid actorUserId, DateTime nowUtc)
    {
        if (Status != SeatStatus.Suspended)
            return Result.Failure(new Error("Seat.InvalidTransition", $"Cannot expire from {Status}."));

        Status = SeatStatus.Expired;
        ExpiredAtUtc = nowUtc;
        Touch(actorUserId, nowUtc);
        return Result.Success();
    }

    public Result CancelBeforeActivation(string reason, Guid actorUserId, DateTime nowUtc)
    {
        if (Status != SeatStatus.Available)
            return Result.Failure(new Error("Seat.InvalidTransition", $"Cannot cancel from {Status}."));

        if (string.IsNullOrWhiteSpace(reason))
            return Result.Failure(new Error("Seat.InvalidReason", "Reason is required."));

        Status = SeatStatus.Cancelled;
        CancelledAtUtc = nowUtc;
        CancellationReason = reason.Length > 500 ? reason[..500] : reason;
        Touch(actorUserId, nowUtc);
        return Result.Success();
    }

    public Result CancelActive(string reason, Guid actorUserId, DateTime nowUtc)
    {
        if (!IsOneOf(Status, SeatStatus.Active, SeatStatus.PastDue))
            return Result.Failure(new Error("Seat.InvalidTransition", $"Cannot cancel from {Status}."));

        if (string.IsNullOrWhiteSpace(reason))
            return Result.Failure(new Error("Seat.InvalidReason", "Reason is required."));

        Status = SeatStatus.Cancelled;
        CancelledAtUtc = nowUtc;
        CancellationReason = reason.Length > 500 ? reason[..500] : reason;
        Touch(actorUserId, nowUtc);
        return Result.Success();
    }

    /// <summary>El dueño quita un asiento suspendido que no va a pagar: termina ya, sin esperar los 30 días.</summary>
    public Result RemoveWhileSuspended(Guid actorUserId, DateTime nowUtc)
    {
        if (Status != SeatStatus.Suspended)
            return Result.Failure(
                new Error("Seat.NotRemovable", $"Only suspended seats can be removed; this one is {Status}.")
            );

        Status = SeatStatus.Expired;
        CancelledAtUtc = nowUtc;
        ExpiredAtUtc = nowUtc;
        CancellationReason = "Removed while suspended.";
        Touch(actorUserId, nowUtc);
        return Result.Success();
    }

    public Result ExpireAfterCancellationPeriodEnded(Guid actorUserId, DateTime nowUtc)
    {
        if (Status != SeatStatus.Cancelled)
            return Result.Failure(new Error("Seat.InvalidTransition", $"Cannot expire from {Status}."));

        Status = SeatStatus.Expired;
        ExpiredAtUtc = nowUtc;
        Touch(actorUserId, nowUtc);
        return Result.Success();
    }

    /// <summary>Programa una renovación de este seat, independiente de la suscripción
    /// base y de cualquier otro seat. Idempotente por <paramref name="idempotencyKey"/>.</summary>
    public Result BeginRenewal(string idempotencyKey, Guid actorUserId, DateTime nowUtc) =>
        BeginRenewal(
            idempotencyKey,
            CurrentPeriodEndUtc is { } end ? BillingCycle.CalculateNext(end) : DateTime.MinValue,
            actorUserId,
            nowUtc
        );

    /// <summary>Renovación hasta <paramref name="newPeriodEndUtc"/>: el que llama decide el fin para alinearlo
    /// con el plan (<see cref="SeatAlignment"/>).</summary>
    public Result BeginRenewal(string idempotencyKey, DateTime newPeriodEndUtc, Guid actorUserId, DateTime nowUtc)
    {
        if (Status != SeatStatus.Active)
            return Result.Failure(new Error("Seat.InvalidTransition", $"Cannot begin renewal from {Status}."));

        if (FindRenewalByKey(idempotencyKey) is not null)
            return Result.Success();

        // PRC-01: un precio agendado entra justo en esta renovación, antes de que el llamador lea el precio.
        ApplyScheduledPriceIfDue();

        if (newPeriodEndUtc <= CurrentPeriodEndUtc!.Value)
            return Result.Failure(new Error("Seat.InvalidPeriod", "Renewal period end must be after the current end."));

        var renewalResult = SubscriptionSeatRenewal.Schedule(
            Id,
            TenantId,
            idempotencyKey,
            CurrentPeriodEndUtc.Value,
            newPeriodEndUtc,
            nowUtc
        );
        if (renewalResult.IsFailure)
            return Result.Failure(renewalResult.Error);

        _renewals.Add(renewalResult.Value);
        Touch(actorUserId, nowUtc);
        return Result.Success();
    }

    /// <summary>Lo pagado a mano cubrió este ítem: los cobros automáticos pendientes ya no salen. Devuelve sus
    /// claves (también las fallidas) para que PaymentApp cancele sus reintentos.</summary>
    public IReadOnlyList<string> SettleUnpaidRenewals(Guid actorUserId, DateTime nowUtc)
    {
        var keys = new List<string>();
        foreach (var renewal in _renewals)
        {
            if (!renewal.IsAwaitingPayment && renewal.Status != RenewalStatus.Failed)
                continue;

            renewal.CancelAutomaticCharge();
            keys.Add(renewal.IdempotencyKey);
        }

        if (keys.Count > 0)
            Touch(actorUserId, nowUtc);
        return keys;
    }

    /// <summary>Alinea el asiento con el plan sin cobro (el tramo es menor al mínimo): programa y cierra la
    /// renovación en un paso. Idempotente por <paramref name="idempotencyKey"/>.</summary>
    public Result AlignWithoutCharge(string idempotencyKey, DateTime newPeriodEndUtc, Guid actorUserId, DateTime nowUtc)
    {
        if (FindRenewalByKey(idempotencyKey) is { Status: RenewalStatus.Succeeded })
            return Result.Success();

        var begun = BeginRenewal(idempotencyKey, newPeriodEndUtc, actorUserId, nowUtc);
        if (begun.IsFailure)
            return begun;

        return CompleteRenewal(FindRenewalByKey(idempotencyKey)!.Id, "aligned-without-charge", actorUserId, nowUtc);
    }

    /// <summary>Programa el cargo del período parcial INICIAL (compra) sobre el período vigente sin
    /// avanzarlo — el equivalente de compra de <see cref="BeginRenewal"/>. Idempotente por
    /// <paramref name="idempotencyKey"/>. Reusa el pipeline de renovación: al confirmarse el pago,
    /// <see cref="CompleteRenewal"/> marca el intento exitoso sin mover el período (ya coincide con el
    /// vigente); si falla, <see cref="FailRenewal"/> lo lleva a PastDue → dunning como una renovación.</summary>
    public Result BeginInitialCharge(string idempotencyKey, Guid actorUserId, DateTime nowUtc)
    {
        if (Status != SeatStatus.Active)
            return Result.Failure(new Error("Seat.InvalidTransition", $"Cannot begin initial charge from {Status}."));

        if (FindRenewalByKey(idempotencyKey) is not null)
            return Result.Success();

        var chargeResult = SubscriptionSeatRenewal.Schedule(
            Id,
            TenantId,
            idempotencyKey,
            CurrentPeriodStartUtc!.Value,
            CurrentPeriodEndUtc!.Value,
            nowUtc
        );
        if (chargeResult.IsFailure)
            return Result.Failure(chargeResult.Error);

        _renewals.Add(chargeResult.Value);
        Touch(actorUserId, nowUtc);
        return Result.Success();
    }

    /// <summary>Prepara el cobro para reactivar un seat Suspended/PastDue: crea un
    /// <see cref="SubscriptionSeatRenewal"/> con período NUEVO (ahora → ahora+ciclo) que al succeed se aplica
    /// vía <see cref="CompleteReactivation"/>. Es análogo a <see cref="BeginRenewal"/> pero exige
    /// Suspended/PastDue en vez de Active, y usa `nowUtc` como periodStart (no el fin del período anterior,
    /// que ya expiró). Idempotente por <paramref name="idempotencyKey"/>.</summary>
    public Result BeginReactivation(
        string idempotencyKey,
        DateTime newPeriodEndUtc,
        Guid actorUserId,
        DateTime nowUtc,
        string? provider = null
    )
    {
        if (Status != SeatStatus.Suspended && Status != SeatStatus.PastDue)
            return Result.Failure(new Error("Seat.InvalidTransition", $"Cannot begin reactivation from {Status}."));

        if (newPeriodEndUtc <= nowUtc)
            return Result.Failure(new Error("Seat.InvalidPeriod", "Reactivation period end must be in the future."));

        if (FindRenewalByKey(idempotencyKey) is not null)
            return Result.Success();

        var renewalResult = SubscriptionSeatRenewal.Schedule(
            Id,
            TenantId,
            idempotencyKey,
            nowUtc,
            newPeriodEndUtc,
            nowUtc
        );
        if (renewalResult.IsFailure)
            return Result.Failure(renewalResult.Error);

        renewalResult.Value.UseCheckoutProvider(provider);
        _renewals.Add(renewalResult.Value);
        Touch(actorUserId, nowUtc);
        return Result.Success();
    }

    /// <summary>Aplica un pago exitoso de reactivación: marca el renewal succeeded y transiciona el seat
    /// Suspended/PastDue → Active con el período nuevo del renewal. Idempotente: si el renewal ya está
    /// Succeeded (reentrega del webhook, retry del consumer) el método es inert y no vuelve a mutar.</summary>
    public Result CompleteReactivation(
        Guid renewalId,
        string? externalPaymentReference,
        Guid actorUserId,
        DateTime nowUtc
    )
    {
        var renewal = FindRenewalById(renewalId);
        if (renewal is null)
            return Result.Failure(new Error("Seat.RenewalNotFound", "Renewal does not exist."));

        // Reentrega: el renewal ya se cerró y el seat ya transicionó. Nada que hacer.
        if (renewal.Status == RenewalStatus.Succeeded)
            return Result.Success();

        var succeeded = CompleteRenewalAttempt(renewal, externalPaymentReference, nowUtc);
        if (succeeded.IsFailure)
            return succeeded;

        if (Status == SeatStatus.Active)
        {
            // Solo cambió la renovación hija: la raíz se toca para que la RowVersion vea el conflicto.
            Touch(actorUserId, nowUtc);
            return Result.Success();
        }

        return ReactivateAfterAdminReview(renewal.PeriodStartUtc, renewal.PeriodEndUtc, actorUserId, nowUtc);
    }

    /// <summary>Aplica una renovación exitosa: avanza el período del seat. No toca la
    /// suscripción base ni otros seats.</summary>
    public Result CompleteRenewal(Guid renewalId, string? externalPaymentReference, Guid actorUserId, DateTime nowUtc)
    {
        var renewal = FindRenewalById(renewalId);
        if (renewal is null)
            return Result.Failure(new Error("Seat.RenewalNotFound", "Renewal does not exist."));

        var succeeded = CompleteRenewalAttempt(renewal, externalPaymentReference, nowUtc);
        if (succeeded.IsFailure)
            return succeeded;

        if (Status != SeatStatus.Active)
            return Result.Failure(new Error("Seat.InvalidTransition", $"Cannot apply renewal while {Status}."));

        CurrentPeriodStartUtc = renewal.PeriodStartUtc;
        CurrentPeriodEndUtc = renewal.PeriodEndUtc;
        NextRenewalAtUtc = renewal.PeriodEndUtc;
        Touch(actorUserId, nowUtc);
        return Result.Success();
    }

    /// <summary>Registra el fallo de una renovación de seat. Si <paramref name="willRetry"/>
    /// es false agota los reintentos y transiciona el seat a PastDue (solo afecta a este
    /// seat, no a la suscripción base ni a otros seats).</summary>
    public Result FailRenewal(
        Guid renewalId,
        string failureCode,
        string failureReason,
        bool willRetry,
        DateTime? nextRetryAtUtc,
        Guid actorUserId,
        DateTime nowUtc
    )
    {
        var renewal = FindRenewalById(renewalId);
        if (renewal is null)
            return Result.Failure(new Error("Seat.RenewalNotFound", "Renewal does not exist."));

        // Mismo freno que la suscripción base: sin esto un seat/add-on sin tarjeta quedaba activo sin pagar.
        var effectiveWillRetry = RenewalRetryPolicy.ShouldRetry(willRetry, renewal.RetryCount, failureCode);
        var markResult = MarkRenewalAttemptFailed(
            renewal,
            failureCode,
            failureReason,
            effectiveWillRetry,
            effectiveWillRetry ? nextRetryAtUtc : null,
            nowUtc
        );
        if (markResult.IsFailure)
            return markResult;

        if (!effectiveWillRetry)
            return MarkPastDueBecauseRenewalFailed(failureCode, actorUserId, nowUtc);

        // Solo cambió la renovación hija: la raíz se toca para que la RowVersion vea el conflicto.
        Touch(actorUserId, nowUtc);
        return Result.Success();
    }

    private static Result CompleteRenewalAttempt(
        SubscriptionSeatRenewal renewal,
        string? externalPaymentReference,
        DateTime nowUtc
    )
    {
        if (renewal.Status != RenewalStatus.Processing)
        {
            var processing = renewal.MarkProcessing(nowUtc);
            if (processing.IsFailure)
                return processing;
        }

        return renewal.MarkSucceeded(externalPaymentReference, nowUtc);
    }

    private static Result MarkRenewalAttemptFailed(
        SubscriptionSeatRenewal renewal,
        string failureCode,
        string failureReason,
        bool willRetry,
        DateTime? nextRetryAtUtc,
        DateTime nowUtc
    )
    {
        if (renewal.Status != RenewalStatus.Processing)
        {
            var processing = renewal.MarkProcessing(nowUtc);
            if (processing.IsFailure)
                return processing;
        }

        return renewal.MarkFailed(failureCode, failureReason, willRetry, nextRetryAtUtc, nowUtc);
    }

    private SubscriptionSeatRenewal? FindRenewalByKey(string idempotencyKey)
    {
        foreach (var renewal in _renewals)
        {
            if (renewal.IdempotencyKey == idempotencyKey)
                return renewal;
        }

        return null;
    }

    private SubscriptionSeatRenewal? FindRenewalById(Guid renewalId)
    {
        foreach (var renewal in _renewals)
        {
            if (renewal.Id == renewalId)
                return renewal;
        }

        return null;
    }

    private static bool IsOneOf(SeatStatus value, params SeatStatus[] candidates)
    {
        foreach (var candidate in candidates)
        {
            if (value == candidate)
                return true;
        }

        return false;
    }

    /// <summary>
    /// PRC-01: una migración agenda el precio de otra edición para la primera renovación desde
    /// <paramref name="effectiveAtUtc"/>. No cambia nada hoy: lo pagado sigue a su precio. Idempotente para la misma
    /// migración; otra migración no la pisa.
    /// </summary>
    public Result SchedulePriceChange(
        ContractedPrice target,
        DateTime effectiveAtUtc,
        Guid migrationId,
        Guid actorUserId,
        DateTime nowUtc
    )
    {
        if (!IsLive)
            return Result.Failure(
                new Error("Seat.InvalidTransition", $"Cannot schedule a price change from {Status}.")
            );

        if (ScheduledPriceMigrationId == migrationId && ScheduledPriceEditionId == target.EditionId)
            return Result.Success();

        if (ScheduledPriceAtUtc is not null)
            return Result.Failure(
                new Error("Seat.PriceChangeAlreadyScheduled", "Another price change is already scheduled.")
            );

        if (CurrentPeriodEndUtc is not { } paidThrough || effectiveAtUtc < paidThrough)
            return Result.Failure(
                new Error("Seat.PriceChangeInsidePaidPeriod", "A new price can only start at a renewal.")
            );

        ScheduledPriceEditionId = target.EditionId;
        ScheduledMonthlyAmount = target.Monthly?.Amount;
        ScheduledYearlyAmount = target.Yearly?.Amount;
        ScheduledPriceAtUtc = effectiveAtUtc;
        ScheduledPriceMigrationId = migrationId;
        Touch(actorUserId, nowUtc);
        return Result.Success();
    }

    /// <summary>Deshace el precio agendado por esa migración, si todavía no entró.</summary>
    public Result CancelScheduledPriceChange(Guid migrationId, Guid actorUserId, DateTime nowUtc)
    {
        if (ScheduledPriceMigrationId != migrationId)
            return Result.Success();

        ClearScheduledPriceChange();
        Touch(actorUserId, nowUtc);
        return Result.Success();
    }

    /// <summary>Si la renovación que empieza al fin del período cae en la fecha agendada, toma ese precio.</summary>
    public bool ApplyScheduledPriceIfDue()
    {
        if (ScheduledPrice is not { } scheduled || CurrentPeriodEndUtc is not { } end || end < ScheduledPriceAtUtc)
            return false;

        UnitPrice = Copy(scheduled.For(BillingCycle) ?? UnitPrice);
        RecordContractedPrice(scheduled);
        ClearScheduledPriceChange();
        return true;
    }

    /// <summary>El precio que cobrará la renovación que empieza en <paramref name="renewalStartUtc"/> (aviso previo).</summary>
    public Money UnitPriceForRenewalAt(DateTime renewalStartUtc) =>
        ScheduledPrice is { } scheduled && renewalStartUtc >= ScheduledPriceAtUtc
            ? scheduled.For(BillingCycle) ?? UnitPrice
            : UnitPrice;

    private void RecordContractedPrice(ContractedPrice contracted)
    {
        PriceEditionId = contracted.EditionId;
        ContractedMonthlyAmount = contracted.Monthly?.Amount;
        ContractedYearlyAmount = contracted.Yearly?.Amount;
    }

    private void ClearScheduledPriceChange()
    {
        ScheduledPriceEditionId = null;
        ScheduledMonthlyAmount = null;
        ScheduledYearlyAmount = null;
        ScheduledPriceAtUtc = null;
        ScheduledPriceMigrationId = null;
    }

    private Money? Amount(decimal? amount) =>
        amount is { } value ? Money.Create(value, UnitPrice.Currency).Value : null;

    private static Money Copy(Money money) => Money.Create(money.Amount, money.Currency).Value;

    private void Touch(Guid actorUserId, DateTime nowUtc)
    {
        UpdatedAtUtc = nowUtc;
        UpdatedBy = actorUserId;
    }
}
