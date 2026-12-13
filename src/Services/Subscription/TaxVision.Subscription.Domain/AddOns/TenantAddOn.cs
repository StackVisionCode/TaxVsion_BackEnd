using BuildingBlocks.Domain;
using BuildingBlocks.Results;
using TaxVision.Subscription.Domain.Pricing;
using TaxVision.Subscription.Domain.Renewals;
using TaxVision.Subscription.Domain.ValueObjects;

namespace TaxVision.Subscription.Domain.AddOns;

/// <summary>
/// Instancia viva de un add-on comprado por un tenant. Independiente de
/// <see cref="Subscriptions.TenantSubscription"/> y de los seats: tiene su propio ciclo
/// comercial y su propia renovación.
/// </summary>
public sealed class TenantAddOn : TenantEntity, IPricedHolding
{
    private readonly List<TenantAddOnRenewal> _renewals = [];

    public Guid AddOnDefinitionId { get; private set; }
    public string AddOnCode { get; private set; } = default!;
    public AddOnStatus Status { get; private set; }
    public int Quantity { get; private set; }
    public BillingCycle BillingCycle { get; private set; }
    public DateTime CurrentPeriodStartUtc { get; private set; }
    public DateTime CurrentPeriodEndUtc { get; private set; }
    public DateTime? NextRenewalAtUtc { get; private set; }
    public bool AutoRenew { get; private set; }
    public Money UnitPrice { get; private set; } = null!;
    public DateTime PurchasedAtUtc { get; private set; }
    public DateTime? CancelledAtUtc { get; private set; }
    public DateTime? SuspendedAtUtc { get; private set; }
    public DateTime? ExpiredAtUtc { get; private set; }

    /// <summary>Desde cuándo está en pausa por la plataforma; null si no lo está.</summary>
    public DateTime? PausedAtUtc { get; private set; }
    public string? CancellationReason { get; private set; }
    public string? SuspensionReason { get; private set; }

    /// <summary>Tamaño al que pasa en la próxima renovación (bajada programada); null si no hay cambio.</summary>
    public Guid? PendingAddOnDefinitionId { get; private set; }
    public string? PendingAddOnCode { get; private set; }
    public decimal? PendingUnitPriceAmount { get; private set; }
    public string? PendingUnitPriceCurrency { get; private set; }

    public Money? PendingUnitPrice =>
        PendingUnitPriceAmount is { } amount && PendingUnitPriceCurrency is { } currency
            ? Money.Create(amount, currency).Value
            : null;
    public DateTime? PendingTierChangeRequestedAtUtc { get; private set; }

    /// <summary>La última bajada programada que no se aplicó, y por qué (p. ej. los archivos no cabían).</summary>
    public DateTime? TierChangeSkippedAtUtc { get; private set; }
    public string? TierChangeSkippedReason { get; private set; }

    /// <summary>PRC-02: la edición comprada y sus dos precios para esta cantidad. Al cambiar de ciclo se usa el otro.</summary>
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

    public IReadOnlyCollection<TenantAddOnRenewal> Renewals => _renewals;

    public ContractedPrice ContractedPrice =>
        new(PriceEditionId, Amount(ContractedMonthlyAmount), Amount(ContractedYearlyAmount));

    public ContractedPrice? ScheduledPrice =>
        ScheduledPriceAtUtc is null
            ? null
            : new(ScheduledPriceEditionId, Amount(ScheduledMonthlyAmount), Amount(ScheduledYearlyAmount));

    int IPricedHolding.Units => Quantity;

    DateTime? IPricedHolding.PaidThroughUtc => CurrentPeriodEndUtc;

    public bool IsLive => Status is AddOnStatus.Active or AddOnStatus.PastDue;

    /// <summary>Lo tiene la oficina aunque esté en pausa: no se vuelve a vender ni choca con su grupo.</summary>
    public bool CountsAsOwned => Status is AddOnStatus.Active or AddOnStatus.PastDue or AddOnStatus.Paused;

    /// <summary>Impide comprar otro igual o del mismo grupo: vigente o en pausa (al reanudar se cobraría dos veces).</summary>
    /// <summary>D-89 (PW-25): da acceso si está activo, o cancelado mientras dure el período ya pagado.</summary>
    public bool GrantsAccess(DateTime nowUtc) =>
        Status == AddOnStatus.Active || (Status == AddOnStatus.Cancelled && CurrentPeriodEndUtc > nowUtc);

    public bool BlocksAnotherPurchase => Status is AddOnStatus.Active or AddOnStatus.Paused;

    private TenantAddOn() { }

    public static Result<TenantAddOn> Purchase(
        Guid tenantId,
        AddOnDefinition definition,
        int quantity,
        Money unitPrice,
        BillingCycle billingCycle,
        bool autoRenew,
        Guid actorUserId,
        DateTime nowUtc,
        Guid? id = null
    )
    {
        if (tenantId == Guid.Empty)
            return Result.Failure<TenantAddOn>(new Error("AddOn.InvalidTenant", "TenantId is required."));

        if (quantity < 1)
            return Result.Failure<TenantAddOn>(new Error("AddOn.InvalidQuantity", "Quantity must be at least 1."));

        var allowed = definition.EnsureQuantityAllowed(quantity);
        if (allowed.IsFailure)
            return Result.Failure<TenantAddOn>(allowed.Error);

        var periodEndUtc = billingCycle.CalculateNext(nowUtc);
        var addOn = new TenantAddOn
        {
            AddOnDefinitionId = definition.Id,
            AddOnCode = definition.Code.Value,
            Status = AddOnStatus.Active,
            Quantity = quantity,
            BillingCycle = billingCycle,
            CurrentPeriodStartUtc = nowUtc,
            CurrentPeriodEndUtc = periodEndUtc,
            NextRenewalAtUtc = periodEndUtc,
            AutoRenew = autoRenew,
            UnitPrice = unitPrice,
            PurchasedAtUtc = nowUtc,
            CreatedAtUtc = nowUtc,
            UpdatedAtUtc = nowUtc,
            CreatedBy = actorUserId,
            UpdatedBy = actorUserId,
        };
        addOn.Id = id ?? addOn.Id;
        addOn.SetTenant(tenantId);
        addOn.RecordContractedPrice(definition.ContractedPriceFor(quantity).WithPaid(billingCycle, unitPrice));
        return Result.Success(addOn);
    }

    /// <summary>Co-terminación: alinea el fin de período y la próxima renovación al de la suscripción
    /// base, para que el add-on venza/renueve en el aniversario del plan y no se desfase.</summary>
    public Result CoTermTo(DateTime subscriptionPeriodEndUtc, Guid actorUserId, DateTime nowUtc)
    {
        if (subscriptionPeriodEndUtc <= CurrentPeriodStartUtc)
            return Result.Failure(
                new Error("AddOn.InvalidCoTerm", "The base period end must be after the add-on period start.")
            );

        CurrentPeriodEndUtc = subscriptionPeriodEndUtc;
        NextRenewalAtUtc = subscriptionPeriodEndUtc;
        Touch(actorUserId, nowUtc);
        return Result.Success();
    }

    /// <summary>Hay una renovación pedida o en cobro: cambiar el período ahora la pisaría.</summary>
    public bool HasRenewalInProgress =>
        _renewals.Any(renewal =>
            renewal.Status is RenewalStatus.Scheduled or RenewalStatus.Processing or RenewalStatus.RetryScheduled
        );

    /// <summary>
    /// Cambio de ciclo de la suscripción: el add-on pasa al ciclo nuevo, a su precio vigente y al mismo período que
    /// la base. Solo un add-on activo y sin renovación en curso.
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
        if (Status != AddOnStatus.Active)
            return Result.Failure(
                new Error("AddOn.CycleSwitchNotActive", "Only an active add-on can change its billing cycle.")
            );

        if (HasRenewalInProgress)
            return Result.Failure(new Error("AddOn.RenewalInProgress", "The add-on is finishing a renewal."));

        if (periodEndUtc <= periodStartUtc)
            return Result.Failure(new Error("AddOn.InvalidPeriod", "The period end must be after its start."));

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
            return Result.Failure(new Error("AddOn.RenewalInProgress", "The add-on is finishing a renewal."));

        BillingCycle = billingCycle;
        // Copia propia: Money es owned type y EF no comparte una instancia entre filas.
        UnitPrice = Money.Create(unitPrice.Amount, unitPrice.Currency).Value;
        Touch(actorUserId, nowUtc);
        return Result.Success();
    }

    public Result MarkPastDueBecauseRenewalFailed(string failureCode, Guid actorUserId, DateTime nowUtc)
    {
        if (Status != AddOnStatus.Active)
            return Result.Failure(new Error("AddOn.InvalidTransition", $"Cannot mark past due from {Status}."));

        if (string.IsNullOrWhiteSpace(failureCode))
            return Result.Failure(new Error("AddOn.InvalidFailureCode", "FailureCode is required."));

        Status = AddOnStatus.PastDue;
        Touch(actorUserId, nowUtc);
        return Result.Success();
    }

    public Result RecoverFromPastDue(Guid actorUserId, DateTime nowUtc)
    {
        if (Status != AddOnStatus.PastDue)
            return Result.Failure(new Error("AddOn.InvalidTransition", $"Cannot recover from {Status}."));

        Status = AddOnStatus.Active;
        Touch(actorUserId, nowUtc);
        return Result.Success();
    }

    /// <summary>Al agotarse los reintentos (PastDue), se suspende de una.</summary>
    public Result SuspendAfterRetriesExhausted(Guid actorUserId, DateTime nowUtc)
    {
        if (Status != AddOnStatus.PastDue)
            return Result.Failure(new Error("AddOn.InvalidTransition", $"Cannot suspend from {Status}."));

        Status = AddOnStatus.Suspended;
        SuspendedAtUtc = nowUtc;
        SuspensionReason = "RenewalFailed";
        Touch(actorUserId, nowUtc);
        return Result.Success();
    }

    public Result ReactivateAfterAdminReview(
        DateTime periodStartUtc,
        DateTime periodEndUtc,
        Guid actorUserId,
        DateTime nowUtc
    )
    {
        if (Status != AddOnStatus.Suspended)
            return Result.Failure(new Error("AddOn.InvalidTransition", $"Cannot reactivate from {Status}."));

        if (periodEndUtc <= periodStartUtc)
            return Result.Failure(new Error("AddOn.InvalidPeriod", "Period end must be after period start."));

        Status = AddOnStatus.Active;
        SuspendedAtUtc = null;
        SuspensionReason = null;
        CurrentPeriodStartUtc = periodStartUtc;
        CurrentPeriodEndUtc = periodEndUtc;
        NextRenewalAtUtc = periodEndUtc;
        Touch(actorUserId, nowUtc);
        return Result.Success();
    }

    public bool HasScheduledTierChange => PendingAddOnDefinitionId is not null;

    /// <summary>Sube de tamaño ya: el cobro de la diferencia lo prepara el llamador sobre el período vigente.</summary>
    public Result UpgradeTier(AddOnDefinition target, AddOnTierChangePlan plan, Guid actorUserId, DateTime nowUtc)
    {
        if (plan.Direction != AddOnTierChangeDirection.Upgrade)
            return Result.Failure(new Error("AddOn.TierChangeWrongDirection", "This change is not an upgrade."));

        if (Status != AddOnStatus.Active)
            return Result.Failure(new Error("AddOn.TierChangeNotActive", "Only an active add-on can change its size."));

        SwitchTo(target.Id, target.Code.Value, plan.TargetUnitPrice);
        RecordContractedPrice(target.ContractedPriceFor(Quantity).WithPaid(BillingCycle, plan.TargetUnitPrice));
        ClearScheduledTierChange();
        Touch(actorUserId, nowUtc);
        return Result.Success();
    }

    /// <summary>Programa la bajada para la renovación; hasta entonces sigue el tamaño pagado.</summary>
    public Result ScheduleTierChange(
        AddOnDefinition target,
        AddOnTierChangePlan plan,
        Guid actorUserId,
        DateTime nowUtc
    )
    {
        if (plan.Direction != AddOnTierChangeDirection.Downgrade)
            return Result.Failure(new Error("AddOn.TierChangeWrongDirection", "This change is not a downgrade."));

        if (Status != AddOnStatus.Active)
            return Result.Failure(new Error("AddOn.TierChangeNotActive", "Only an active add-on can change its size."));

        PendingAddOnDefinitionId = target.Id;
        PendingAddOnCode = target.Code.Value;
        PendingUnitPriceAmount = plan.TargetUnitPrice.Amount;
        PendingUnitPriceCurrency = plan.TargetUnitPrice.Currency;
        PendingTierChangeRequestedAtUtc = nowUtc;
        TierChangeSkippedAtUtc = null;
        TierChangeSkippedReason = null;
        Touch(actorUserId, nowUtc);
        return Result.Success();
    }

    public Result CancelScheduledTierChange(Guid actorUserId, DateTime nowUtc)
    {
        if (!HasScheduledTierChange)
            return Result.Failure(new Error("AddOn.NoTierChangeScheduled", "There is no size change scheduled."));

        ClearScheduledTierChange();
        Touch(actorUserId, nowUtc);
        return Result.Success();
    }

    /// <summary>En la renovación: pasa al tamaño y precio programados.</summary>
    public Result ApplyScheduledTierChange(Guid actorUserId, DateTime nowUtc)
    {
        if (
            PendingAddOnDefinitionId is not { } definitionId
            || PendingAddOnCode is null
            || PendingUnitPrice is not { } price
        )
            return Result.Failure(new Error("AddOn.NoTierChangeScheduled", "There is no size change scheduled."));

        SwitchTo(definitionId, PendingAddOnCode, price);
        ClearScheduledTierChange();
        Touch(actorUserId, nowUtc);
        return Result.Success();
    }

    /// <summary>En la renovación: la bajada no se aplica y se conserva el tamaño actual, con el motivo.</summary>
    public Result SkipScheduledTierChange(string reason, Guid actorUserId, DateTime nowUtc)
    {
        if (!HasScheduledTierChange)
            return Result.Failure(new Error("AddOn.NoTierChangeScheduled", "There is no size change scheduled."));

        ClearScheduledTierChange();
        TierChangeSkippedAtUtc = nowUtc;
        TierChangeSkippedReason = reason;
        Touch(actorUserId, nowUtc);
        return Result.Success();
    }

    private void SwitchTo(Guid definitionId, string code, Money unitPrice)
    {
        AddOnDefinitionId = definitionId;
        AddOnCode = code;
        UnitPrice = Money.Create(unitPrice.Amount, unitPrice.Currency).Value;
        // Otro tamaño es otro add-on: sus precios guardados y lo agendado eran del anterior.
        RecordContractedPrice(ContractedPrice.None);
        ClearScheduledPriceChange();
    }

    private void ClearScheduledTierChange()
    {
        PendingAddOnDefinitionId = null;
        PendingAddOnCode = null;
        PendingUnitPriceAmount = null;
        PendingUnitPriceCurrency = null;
        PendingTierChangeRequestedAtUtc = null;
    }

    /// <summary>
    /// La plataforma pausó todas sus capacidades: deja de renovarse y de cobrarse, y lo pagado queda guardado para
    /// cuando vuelva. Devuelve las claves de los cobros pendientes que se cancelan, para que PaymentApp no reintente.
    /// </summary>
    public Result<IReadOnlyList<string>> Pause(Guid actorUserId, DateTime nowUtc)
    {
        if (!IsOneOf(Status, AddOnStatus.Active, AddOnStatus.PastDue))
            return Result.Failure<IReadOnlyList<string>>(
                new Error("AddOn.InvalidTransition", $"Cannot pause from {Status}.")
            );

        var superseded = SettleUnpaidRenewals(actorUserId, nowUtc);
        Status = AddOnStatus.Paused;
        PausedAtUtc = nowUtc;
        NextRenewalAtUtc = null;
        Touch(actorUserId, nowUtc);
        return Result.Success(superseded);
    }

    /// <summary>
    /// La capacidad volvió: el fin de lo pagado se corre lo que duró la pausa (D-2). Si no quedaba nada pagado, se
    /// renueva ya.
    /// </summary>
    public Result Resume(Guid actorUserId, DateTime nowUtc)
    {
        if (Status != AddOnStatus.Paused || PausedAtUtc is not { } pausedAtUtc)
            return Result.Failure(new Error("AddOn.InvalidTransition", $"Cannot resume from {Status}."));

        var unused = CurrentPeriodEndUtc > pausedAtUtc ? CurrentPeriodEndUtc - pausedAtUtc : TimeSpan.Zero;
        Status = AddOnStatus.Active;
        PausedAtUtc = null;
        CurrentPeriodEndUtc = nowUtc + unused;
        NextRenewalAtUtc = CurrentPeriodEndUtc;
        Touch(actorUserId, nowUtc);
        return Result.Success();
    }

    public Result CancelActive(string reason, Guid actorUserId, DateTime nowUtc)
    {
        if (!IsOneOf(Status, AddOnStatus.Active, AddOnStatus.PastDue, AddOnStatus.Paused))
            return Result.Failure(new Error("AddOn.InvalidTransition", $"Cannot cancel from {Status}."));

        if (string.IsNullOrWhiteSpace(reason))
            return Result.Failure(new Error("AddOn.InvalidReason", "Reason is required."));

        // D-89 (PW-25): sirve hasta el fin del período pagado, no se renueva y no hay reembolso parcial.
        Status = AddOnStatus.Cancelled;
        CancelledAtUtc = nowUtc;
        CancellationReason = reason.Length > 500 ? reason[..500] : reason;
        AutoRenew = false;
        NextRenewalAtUtc = null;
        Touch(actorUserId, nowUtc);
        return Result.Success();
    }

    /// <summary>Absorción: el tenant subió a un plan que ya incluye el módulo de este add-on, así que se
    /// cancela para no cobrar dos veces por la misma feature. Distinto de <see cref="CancelActive"/> por
    /// la intención (lo dispara el sistema en el upgrade, no el usuario) — de ahí el método explícito.</summary>
    public Result SupersedeByPlan(string reason, Guid actorUserId, DateTime nowUtc)
    {
        if (!IsOneOf(Status, AddOnStatus.Active, AddOnStatus.PastDue, AddOnStatus.Paused))
            return Result.Failure(new Error("AddOn.InvalidTransition", $"Cannot supersede from {Status}."));

        if (string.IsNullOrWhiteSpace(reason))
            return Result.Failure(new Error("AddOn.InvalidReason", "Reason is required."));

        Status = AddOnStatus.Cancelled;
        CancelledAtUtc = nowUtc;
        CancellationReason = reason.Length > 500 ? reason[..500] : reason;
        Touch(actorUserId, nowUtc);
        return Result.Success();
    }

    public Result ExpireAfterCancellationPeriodEnded(Guid actorUserId, DateTime nowUtc)
    {
        if (Status != AddOnStatus.Cancelled)
            return Result.Failure(new Error("AddOn.InvalidTransition", $"Cannot expire from {Status}."));

        Status = AddOnStatus.Expired;
        ExpiredAtUtc = nowUtc;
        Touch(actorUserId, nowUtc);
        return Result.Success();
    }

    public Result ExpireAfterSuspensionTimeout(Guid actorUserId, DateTime nowUtc)
    {
        if (Status != AddOnStatus.Suspended)
            return Result.Failure(new Error("AddOn.InvalidTransition", $"Cannot expire from {Status}."));

        Status = AddOnStatus.Expired;
        ExpiredAtUtc = nowUtc;
        Touch(actorUserId, nowUtc);
        return Result.Success();
    }

    /// <summary>Programa el cargo del período parcial inicial (prorrateado) sobre el período ACTUAL del
    /// add-on. A diferencia de <see cref="BeginRenewal"/> no avanza el período; solo materializa un
    /// registro para que el flujo de pago (éxito/fallo) quede trazado. Idempotente por <paramref name="idempotencyKey"/>.</summary>
    public Result BeginInitialCharge(string idempotencyKey, Guid actorUserId, DateTime nowUtc)
    {
        if (Status != AddOnStatus.Active)
            return Result.Failure(new Error("AddOn.InvalidTransition", $"Cannot begin initial charge from {Status}."));

        if (FindRenewalByKey(idempotencyKey) is not null)
            return Result.Success();

        var renewalResult = TenantAddOnRenewal.Schedule(
            Id,
            TenantId,
            idempotencyKey,
            CurrentPeriodStartUtc,
            CurrentPeriodEndUtc,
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

    /// <summary>Programa una renovación de este add-on hasta <paramref name="newPeriodEndUtc"/>, que el
    /// llamador co-termina al aniversario de la suscripción base. Idempotente por <paramref name="idempotencyKey"/>.</summary>
    public Result BeginRenewal(string idempotencyKey, DateTime newPeriodEndUtc, Guid actorUserId, DateTime nowUtc)
    {
        if (Status != AddOnStatus.Active)
            return Result.Failure(new Error("AddOn.InvalidTransition", $"Cannot begin renewal from {Status}."));

        if (FindRenewalByKey(idempotencyKey) is not null)
            return Result.Success();

        // PRC-01: un precio agendado entra justo en esta renovación, antes de que el llamador lea el precio.
        ApplyScheduledPriceIfDue();
        var renewalResult = TenantAddOnRenewal.Schedule(
            Id,
            TenantId,
            idempotencyKey,
            CurrentPeriodEndUtc,
            newPeriodEndUtc,
            nowUtc
        );
        if (renewalResult.IsFailure)
            return Result.Failure(renewalResult.Error);

        _renewals.Add(renewalResult.Value);
        Touch(actorUserId, nowUtc);
        return Result.Success();
    }

    /// <summary>Aplica una renovación exitosa: avanza el período del add-on. No toca la
    /// suscripción base ni los seats.</summary>
    public Result CompleteRenewal(Guid renewalId, string? externalPaymentReference, Guid actorUserId, DateTime nowUtc)
    {
        var renewal = FindRenewalById(renewalId);
        if (renewal is null)
            return Result.Failure(new Error("AddOn.RenewalNotFound", "Renewal does not exist."));

        var succeeded = CompleteRenewalAttempt(renewal, externalPaymentReference, nowUtc);
        if (succeeded.IsFailure)
            return succeeded;

        if (Status != AddOnStatus.Active)
            return Result.Failure(new Error("AddOn.InvalidTransition", $"Cannot apply renewal while {Status}."));

        CurrentPeriodStartUtc = renewal.PeriodStartUtc;
        CurrentPeriodEndUtc = renewal.PeriodEndUtc;
        NextRenewalAtUtc = renewal.PeriodEndUtc;
        Touch(actorUserId, nowUtc);
        return Result.Success();
    }

    /// <summary>Registra el fallo de una renovación de add-on. Si <paramref name="willRetry"/>
    /// es false agota los reintentos y transiciona el add-on a PastDue.</summary>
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
            return Result.Failure(new Error("AddOn.RenewalNotFound", "Renewal does not exist."));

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
        TenantAddOnRenewal renewal,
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
        TenantAddOnRenewal renewal,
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
                new Error("AddOn.InvalidTransition", $"Cannot schedule a price change from {Status}.")
            );

        if (ScheduledPriceMigrationId == migrationId && ScheduledPriceEditionId == target.EditionId)
            return Result.Success();

        if (ScheduledPriceAtUtc is not null)
            return Result.Failure(
                new Error("AddOn.PriceChangeAlreadyScheduled", "Another price change is already scheduled.")
            );

        if (effectiveAtUtc < CurrentPeriodEndUtc)
            return Result.Failure(
                new Error("AddOn.PriceChangeInsidePaidPeriod", "A new price can only start at a renewal.")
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
        if (ScheduledPrice is not { } scheduled || CurrentPeriodEndUtc < ScheduledPriceAtUtc)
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

    private TenantAddOnRenewal? FindRenewalByKey(string idempotencyKey)
    {
        foreach (var renewal in _renewals)
        {
            if (renewal.IdempotencyKey == idempotencyKey)
                return renewal;
        }

        return null;
    }

    private TenantAddOnRenewal? FindRenewalById(Guid renewalId)
    {
        foreach (var renewal in _renewals)
        {
            if (renewal.Id == renewalId)
                return renewal;
        }

        return null;
    }

    private static bool IsOneOf(AddOnStatus value, params AddOnStatus[] candidates)
    {
        foreach (var candidate in candidates)
        {
            if (value == candidate)
                return true;
        }

        return false;
    }

    private void Touch(Guid actorUserId, DateTime nowUtc)
    {
        UpdatedAtUtc = nowUtc;
        UpdatedBy = actorUserId;
    }
}
