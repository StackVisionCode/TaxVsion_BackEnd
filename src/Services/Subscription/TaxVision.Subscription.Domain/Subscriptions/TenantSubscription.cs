using BuildingBlocks.Domain;
using BuildingBlocks.Results;
using TaxVision.Subscription.Domain.Plans;
using TaxVision.Subscription.Domain.Renewals;
using TaxVision.Subscription.Domain.Settings;
using TaxVision.Subscription.Domain.Subscriptions.Events;
using TaxVision.Subscription.Domain.ValueObjects;

namespace TaxVision.Subscription.Domain.Subscriptions;

/// <summary>
/// Derecho comercial y de acceso de un tenant a la plataforma. Un registro activo por
/// tenant. Independiente de los asientos (<see cref="Seats.SubscriptionSeat"/>): renovar
/// esta suscripción no renueva seats, y viceversa. Cada transición de estado es un método
/// explícito con su propia precondición — no existe un ChangeStatus(...) genérico. Las transiciones que se
/// anuncian registran <see cref="SubscriptionStatusChangedDomainEvent"/>.
/// </summary>
public sealed partial class TenantSubscription : AggregateRoot
{
    private readonly List<TenantSubscriptionRenewal> _renewals = [];
    private readonly List<PlanChangeRequest> _planChangeRequests = [];
    private readonly List<PendingDowngrade> _pendingDowngrades = [];

    public Guid PlanId { get; private set; }
    public Guid PlanVersionId { get; private set; }
    public string PlanCode { get; private set; } = default!;
    public SubscriptionStatus Status { get; private set; }
    public BillingCycle BillingCycle { get; private set; }

    public DateTime CurrentPeriodStartUtc { get; private set; }
    public DateTime CurrentPeriodEndUtc { get; private set; }
    public DateTime? NextRenewalAtUtc { get; private set; }
    public DateTime? TrialEndsAtUtc { get; private set; }

    /// <summary>D11: edición a la que pasa en su primera renovación desde esta fecha (migración agendada).</summary>
    public Guid? ScheduledVersionId { get; private set; }
    public DateTime? ScheduledVersionAtUtc { get; private set; }
    public Guid? ScheduledByMigrationId { get; private set; }
    public DateTime? CancelledAtUtc { get; private set; }
    public DateTime? SuspendedAtUtc { get; private set; }
    public DateTime? ExpiredAtUtc { get; private set; }
    public string? CancellationReason { get; private set; }

    /// <summary>Cancelación programada al fin del período: el tenant sigue con acceso y pagado hasta
    /// <see cref="CurrentPeriodEndUtc"/>, y ahí expira en vez de renovar. NO es un estado: mientras tanto la
    /// suscripción sigue Active, que es justo lo que da acceso. Se deshace con <see cref="ResumeCancellation"/>.</summary>
    public bool CancelAtPeriodEnd { get; private set; }
    public DateTime? CancellationScheduledAtUtc { get; private set; }
    public string? SuspensionReason { get; private set; }

    public DateTime CreatedAtUtc { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    [UserReference(UserReferenceKind.Provenance)]
    public Guid CreatedBy { get; private set; }

    [UserReference(UserReferenceKind.Provenance)]
    public Guid UpdatedBy { get; private set; }

    /// <summary>Token de concurrencia optimista (rowversion SQL Server). Sin esto, dos
    /// requests concurrentes de RequestUpgrade (p.ej. doble-submit del usuario) pueden pasar
    /// el guard de "ya hay un AwaitingPayment" en memoria a la vez — cada uno lee la misma
    /// foto sin el AwaitingPayment del otro, y ambos confirman su cobro por Stripe. Con el
    /// token, el segundo SaveChangesAsync falla con DbUpdateConcurrencyException en vez de
    /// commitear; Wolverine reintenta el mensaje (ver Policies.OnException en Program.cs) y en
    /// el reintento el guard sí ve el AwaitingPayment ya persistido.</summary>
    public byte[] RowVersion { get; private set; } = [];

    /// <summary>V2-F6-L03: la versión que ve el operador, sacada de <see cref="RowVersion"/>. Otra en una escritura = conflicto.</summary>
    public long Version =>
        RowVersion is { Length: 8 } bytes ? (long)System.Buffers.Binary.BinaryPrimitives.ReadUInt64BigEndian(bytes) : 0;

    public IReadOnlyCollection<TenantSubscriptionRenewal> Renewals => _renewals;
    public IReadOnlyCollection<PlanChangeRequest> PlanChangeRequests => _planChangeRequests;
    public IReadOnlyCollection<PendingDowngrade> PendingDowngrades => _pendingDowngrades;

    /// <summary>PayFlow (Fase 16) — presente solo para suscripciones activadas vía
    /// <c>internal/subscriptions/activate-from-onboarding</c>. Único índice filtrado: idempotencia
    /// de ese endpoint contra reintentos del mismo comando M2M.</summary>
    public Guid? OnboardingId { get; private set; }

    /// <summary>Cobro retenido porque la plataforma suspendió o cerró la oficina. Null = se cobra normal.</summary>
    public DateTime? BillingHeldAtUtc { get; private set; }

    /// <summary>Cuándo se liberó la última retención: da margen a la renovación antes de suspender por vencida.</summary>
    public DateTime? BillingHoldReleasedAtUtc { get; private set; }

    /// <summary>Versión de la oficina del último estado aplicado: un mensaje más viejo no deshace uno nuevo.</summary>
    public long? BillingHoldTenantVersion { get; private set; }

    public bool IsBillingHeld => BillingHeldAtUtc is not null;

    private TenantSubscription() { }

    /// <summary>Fin de período de la base al que co-terminar un add-on cuyo período termina en
    /// <paramref name="addOnPeriodEndUtc"/>: el fin vigente si la base ya avanzó su ciclo, o el
    /// siguiente aniversario del plan si aún no.</summary>
    public DateTime NextCoTermEnd(DateTime addOnPeriodEndUtc) =>
        CurrentPeriodEndUtc > addOnPeriodEndUtc ? CurrentPeriodEndUtc : BillingCycle.CalculateNext(addOnPeriodEndUtc);

    public static Result<TenantSubscription> StartTrial(
        Guid tenantId,
        SubscriptionPlan plan,
        SubscriptionPlanVersion planVersion,
        int trialDays,
        Guid actorUserId,
        DateTime nowUtc
    )
    {
        var tenantGuard = EnsureTenant(tenantId);
        if (tenantGuard.IsFailure)
            return Result.Failure<TenantSubscription>(tenantGuard.Error);

        if (trialDays is < 1 or > 90)
            return Result.Failure<TenantSubscription>(
                new Error("Subscription.InvalidTrialDays", "Trial days must be between 1 and 90.")
            );

        var subscription = new TenantSubscription
        {
            PlanId = plan.Id,
            PlanVersionId = planVersion.Id,
            PlanCode = plan.Code.Value,
            Status = SubscriptionStatus.Trialing,
            BillingCycle = BillingCycle.Monthly,
            CurrentPeriodStartUtc = nowUtc,
            CurrentPeriodEndUtc = nowUtc.AddDays(trialDays),
            NextRenewalAtUtc = nowUtc.AddDays(trialDays),
            TrialEndsAtUtc = nowUtc.AddDays(trialDays),
            CreatedAtUtc = nowUtc,
            UpdatedAtUtc = nowUtc,
            CreatedBy = actorUserId,
            UpdatedBy = actorUserId,
        };
        subscription.SetTenant(tenantId);
        return Result.Success(subscription);
    }

    public static Result<TenantSubscription> ActivateImmediately(
        Guid tenantId,
        SubscriptionPlan plan,
        SubscriptionPlanVersion planVersion,
        BillingCycle billingCycle,
        DateTime periodStartUtc,
        DateTime periodEndUtc,
        Guid actorUserId,
        DateTime nowUtc,
        Guid? onboardingId = null
    )
    {
        var tenantGuard = EnsureTenant(tenantId);
        if (tenantGuard.IsFailure)
            return Result.Failure<TenantSubscription>(tenantGuard.Error);

        if (periodEndUtc <= periodStartUtc)
        {
            return Result.Failure<TenantSubscription>(
                new Error("Subscription.InvalidPeriod", "Period end must be after period start.")
            );
        }

        var subscription = new TenantSubscription
        {
            PlanId = plan.Id,
            PlanVersionId = planVersion.Id,
            PlanCode = plan.Code.Value,
            Status = SubscriptionStatus.Active,
            BillingCycle = billingCycle,
            CurrentPeriodStartUtc = periodStartUtc,
            CurrentPeriodEndUtc = periodEndUtc,
            NextRenewalAtUtc = periodEndUtc,
            CreatedAtUtc = nowUtc,
            UpdatedAtUtc = nowUtc,
            CreatedBy = actorUserId,
            UpdatedBy = actorUserId,
            OnboardingId = onboardingId,
        };
        subscription.SetTenant(tenantId);
        return Result.Success(subscription);
    }

    /// <summary><paramref name="newBillingCycle"/> es opcional (self-service activation
    /// puede elegir Monthly/Yearly junto con la activación) — validar que el plan lo soporte
    /// es responsabilidad del caller (mismo contrato que <see cref="ActivateImmediately"/>),
    /// esta entidad no conoce <c>SubscriptionPlanVersion</c> acá.</summary>
    public Result ConvertTrialToActive(
        DateTime periodStartUtc,
        DateTime periodEndUtc,
        BillingCycle? newBillingCycle,
        Guid actorUserId,
        DateTime nowUtc
    )
    {
        if (Status != SubscriptionStatus.Trialing)
            return Result.Failure(new Error("Subscription.InvalidTransition", $"Cannot convert trial from {Status}."));

        if (periodEndUtc <= periodStartUtc)
            return Result.Failure(new Error("Subscription.InvalidPeriod", "Period end must be after period start."));

        Status = SubscriptionStatus.Active;
        CurrentPeriodStartUtc = periodStartUtc;
        CurrentPeriodEndUtc = periodEndUtc;
        NextRenewalAtUtc = periodEndUtc;
        TrialEndsAtUtc = null;
        if (newBillingCycle is not null)
            BillingCycle = newBillingCycle.Value;
        Touch(actorUserId, nowUtc);
        return Result.Success();
    }

    public Result ExpireTrialWithoutConversion(Guid actorUserId, DateTime nowUtc)
    {
        if (Status != SubscriptionStatus.Trialing)
            return Result.Failure(new Error("Subscription.InvalidTransition", $"Cannot expire trial from {Status}."));

        var previous = Status;
        Status = SubscriptionStatus.Expired;
        ExpiredAtUtc = nowUtc;
        Touch(actorUserId, nowUtc);
        AnnounceStatusChange(previous, SubscriptionStatusChangeReason.TrialEnded, actorUserId, nowUtc);
        return Result.Success();
    }

    /// <summary>Sin prorrateo: si <paramref name="newBillingCycle"/> viene informado, se
    /// fija de una — no se recalcula ni se cobra nada por el período en curso. El período
    /// vigente sigue como estaba (ya pago con el ciclo/precio anteriores); la PRÓXIMA
    /// renovación es la que arma el intent con el precio del ciclo nuevo (ver
    /// <see cref="BeginRenewal"/>, que ya resuelve el precio contra <see cref="BillingCycle"/>
    /// vigente en ese momento).</summary>
    public Result ChangePlan(
        SubscriptionPlan newPlan,
        SubscriptionPlanVersion newPlanVersion,
        BillingCycle? newBillingCycle,
        Guid actorUserId,
        DateTime nowUtc
    )
    {
        if (!IsOneOf(Status, SubscriptionStatus.Trialing, SubscriptionStatus.Active))
            return Result.Failure(new Error("Subscription.InvalidTransition", $"Cannot change plan from {Status}."));

        if (newBillingCycle is not null && !newPlanVersion.SupportedBillingCycles.Contains(newBillingCycle.Value))
        {
            return Result.Failure(
                new Error(
                    "Subscription.UnsupportedBillingCycle",
                    $"Plan {newPlan.Code.Value} does not support billing cycle {newBillingCycle.Value}."
                )
            );
        }

        var cycleChanged = newBillingCycle is not null && newBillingCycle.Value != BillingCycle;
        if (PlanId == newPlan.Id && PlanVersionId == newPlanVersion.Id && !cycleChanged)
            return Result.Success();

        // Cambiar de plan implica que el usuario se queda: deshace una cancelación agendada antes.
        ClearScheduledCancellation();

        var versionChanged = PlanId != newPlan.Id || PlanVersionId != newPlanVersion.Id;
        PlanId = newPlan.Id;
        PlanVersionId = newPlanVersion.Id;
        // Un cambio de plan o edición pedido por la oficina deja sin efecto la migración agendada.
        if (versionChanged)
            ClearScheduledVersionChange();
        PlanCode = newPlan.Code.Value;
        if (newBillingCycle is not null)
            BillingCycle = newBillingCycle.Value;
        // Un descuento limitado al plan anterior no sigue en el plan nuevo.
        EndDiscountIfPlanNotCovered(PlanCode, nowUtc);
        Touch(actorUserId, nowUtc);
        return Result.Success();
    }

    public static readonly Error RebaselineWorsens = new(
        "Subscription.RebaselineWorsens",
        "The new edition removes or lowers something for this office; it needs a migration with notice."
    );

    /// <summary>
    /// R1: pasa la oficina a otra edición de su MISMO plan con los mismos términos comerciales. No cambia precio,
    /// asientos, almacenamiento ni invitaciones; solo la ancla a una edición completa (módulos y claves vigentes).
    /// Idempotente.
    /// </summary>
    public Result RebaselineVersion(
        SubscriptionPlan plan,
        Guid targetVersionId,
        string reason,
        Guid actorUserId,
        DateTime nowUtc
    )
    {
        var target = plan.Id == PlanId ? plan.Versions.FirstOrDefault(v => v.Id == targetVersionId) : null;
        if (target is null)
            return Result.Failure(
                new Error("Subscription.RebaselineVersionNotInPlan", "The edition does not belong to this plan.")
            );

        if (target.Id == PlanVersionId)
            return Result.Success();

        var current = plan.Versions.FirstOrDefault(v => v.Id == PlanVersionId);
        if (current is null)
            return Result.Failure(
                new Error("Subscription.ContractedVersionNotFound", "The contracted plan edition does not exist.")
            );

        if (CommercialTerms.Of(current) != CommercialTerms.Of(target))
            return Result.Failure(
                new Error(
                    "Subscription.RebaselineTermsDiffer",
                    "The editions have different commercial terms; moving the office needs an explicit migration."
                )
            );

        // PW-03 (D-20): lo que le quita algo a la oficina no entra hoy; va por migración con 30 días de aviso.
        if (EditionWorsening.Of(current, target).Count > 0)
            return Result.Failure(RebaselineWorsens);

        var from = PlanVersionId;
        PlanVersionId = target.Id;
        Touch(actorUserId, nowUtc);
        AddDomainEvent(
            new SubscriptionVersionRebaselinedDomainEvent(
                TenantId,
                Id,
                PlanId,
                from,
                target.Id,
                reason,
                actorUserId,
                nowUtc
            )
        );
        return Result.Success();
    }

    /// <summary>
    /// D11: agenda el paso a otra edición del MISMO plan para la primera renovación desde <paramref name="effectiveAtUtc"/>.
    /// No cambia nada hoy. Idempotente para la misma migración; otra migración no puede pisarla.
    /// </summary>
    public Result ScheduleVersionChange(
        SubscriptionPlan plan,
        Guid toVersionId,
        DateTime effectiveAtUtc,
        Guid migrationId,
        string changeSummary,
        Guid actorUserId,
        DateTime nowUtc,
        ScheduledPriceChange? priceChange = null
    )
    {
        var target = VersionOfOwnPlan(plan, toVersionId);
        if (target.IsFailure)
            return target;

        if (!IsOneOf(Status, SubscriptionStatus.Trialing, SubscriptionStatus.Active, SubscriptionStatus.PastDue))
            return Result.Failure(
                new Error("Subscription.InvalidTransition", $"Cannot schedule an edition change from {Status}.")
            );

        if (ScheduledByMigrationId == migrationId && ScheduledVersionId == toVersionId)
            return Result.Success();

        if (ScheduledVersionId is not null)
            return Result.Failure(
                new Error("Subscription.VersionChangeAlreadyScheduled", "Another edition change is already scheduled.")
            );

        if (PlanVersionId == toVersionId)
            return Result.Success();

        if (HasPendingPlanChange())
            return Result.Failure(
                new Error("Subscription.HasPendingPlanChange", "The office has a plan change in progress.")
            );

        ScheduledVersionId = toVersionId;
        ScheduledVersionAtUtc = effectiveAtUtc;
        ScheduledByMigrationId = migrationId;
        Touch(actorUserId, nowUtc);
        AddDomainEvent(
            new SubscriptionVersionChangeScheduledDomainEvent(
                TenantId,
                Id,
                PlanId,
                PlanCode,
                PlanVersionId,
                toVersionId,
                effectiveAtUtc,
                migrationId,
                changeSummary,
                Status,
                actorUserId,
                nowUtc,
                plan.Name,
                priceChange
            )
        );
        return Result.Success();
    }

    /// <summary>
    /// V2-F6-L17: el operador corre el fin del período pagado. Exige la versión que vio, días entre 1 y el máximo de la
    /// plataforma, suscripción activa y nada en vuelo (renovación por cobrar o cambio de plan).
    /// </summary>
    public Result ExtendPeriod(int days, int maxDays, long expectedVersion, Guid actorUserId, DateTime nowUtc)
    {
        if (Version != expectedVersion)
            return Result.Failure(
                new Error("Subscription.VersionConflict", "The subscription changed. Reload it and try again.")
            );

        if (days < 1 || days > maxDays)
            return Result.Failure(
                new Error(
                    "Subscription.ExtensionDaysOutOfRange",
                    $"The extension must be between 1 and {maxDays} days."
                )
            );

        if (Status != SubscriptionStatus.Active)
            return Result.Failure(
                new Error("Subscription.InvalidTransition", $"Cannot extend the period from {Status}.")
            );

        if (_renewals.Any(renewal => renewal.IsAwaitingPayment))
            return Result.Failure(
                new Error("Subscription.RenewalInProgress", "A renewal is being charged. Try again when it settles.")
            );

        if (HasPendingPlanChange())
            return Result.Failure(
                new Error("Subscription.HasPendingPlanChange", "The office has a plan change in progress.")
            );

        var previousEndUtc = CurrentPeriodEndUtc;
        CurrentPeriodEndUtc = previousEndUtc.AddDays(days);
        NextRenewalAtUtc = NextRenewalAtUtc?.AddDays(days);
        Touch(actorUserId, nowUtc);
        AddDomainEvent(
            new SubscriptionPeriodExtendedDomainEvent(
                TenantId,
                Id,
                Status,
                previousEndUtc,
                CurrentPeriodEndUtc,
                days,
                actorUserId,
                nowUtc
            )
        );
        return Result.Success();
    }

    /// <summary>Si el cambio agendado ya venció, lo aplica. Lo llaman la renovación y el cobro de renovación.</summary>
    public Result<bool> ApplyScheduledVersionChangeIfDue(DateTime nowUtc)
    {
        if (ScheduledVersionId is not { } toVersionId || ScheduledVersionAtUtc is not { } at || nowUtc < at)
            return Result.Success(false);

        var from = PlanVersionId;
        var migrationId = ScheduledByMigrationId;
        PlanVersionId = toVersionId;
        ClearScheduledVersionChange();
        Touch(Guid.Empty, nowUtc);
        AddDomainEvent(
            new SubscriptionVersionChangedDomainEvent(TenantId, Id, PlanId, from, toVersionId, migrationId, nowUtc)
        );
        return Result.Success(true);
    }

    /// <summary>D11: pasa ya a otra edición del mismo plan. Solo para migraciones que son pura mejora.</summary>
    public Result ApplyVersionChangeNow(
        SubscriptionPlan plan,
        Guid toVersionId,
        Guid migrationId,
        Guid actorUserId,
        DateTime nowUtc
    )
    {
        var target = VersionOfOwnPlan(plan, toVersionId);
        if (target.IsFailure)
            return target;

        if (IsOneOf(Status, SubscriptionStatus.Cancelled, SubscriptionStatus.Expired))
            return Result.Failure(
                new Error("Subscription.InvalidTransition", $"Cannot change the edition from {Status}.")
            );

        if (PlanVersionId == toVersionId)
            return Result.Success();

        if (HasPendingPlanChange())
            return Result.Failure(
                new Error("Subscription.HasPendingPlanChange", "The office has a plan change in progress.")
            );

        var from = PlanVersionId;
        PlanVersionId = toVersionId;
        ClearScheduledVersionChange();
        Touch(actorUserId, nowUtc);
        AddDomainEvent(
            new SubscriptionVersionChangedDomainEvent(TenantId, Id, PlanId, from, toVersionId, migrationId, nowUtc)
        );
        return Result.Success();
    }

    /// <summary>Deshace el cambio agendado por esa migración (si todavía no se aplicó).</summary>
    public Result CancelScheduledVersionChange(Guid migrationId, Guid actorUserId, DateTime nowUtc)
    {
        if (ScheduledByMigrationId != migrationId)
            return Result.Success();

        ClearScheduledVersionChange();
        Touch(actorUserId, nowUtc);
        return Result.Success();
    }

    private Result VersionOfOwnPlan(SubscriptionPlan plan, Guid versionId) =>
        plan.Id == PlanId && plan.Versions.Any(version => version.Id == versionId)
            ? Result.Success()
            : Result.Failure(
                new Error("Subscription.VersionNotInPlan", "The edition does not belong to the office's plan.")
            );

    /// <summary>
    /// La renovación de un add-on o asiento espera: mientras un cambio espera su cobro (el pago lo cambia de ciclo), o
    /// si hay un paso a otro ciclo agendado que llega antes que el fin del extra (la base lo aplica primero).
    /// </summary>
    public bool HoldsExtraRenewals(DateTime extraPeriodEndUtc) =>
        IsBillingHeld
        || _planChangeRequests.Any(request => request.Status == PlanChangeRequestStatus.AwaitingPayment)
        || (
            FindScheduledDowngrade() is { ToBillingCycle: { } cycle }
            && cycle != BillingCycle
            && extraPeriodEndUtc >= CurrentPeriodEndUtc
        );

    /// <summary>
    /// Aplica el estado administrativo de la oficina (Tenant): inactiva retiene el cobro, activa lo libera.
    /// No toca el estado comercial. Devuelve si cambió algo.
    /// </summary>
    public bool ApplyTenantStatus(bool tenantIsActive, long? tenantVersion, DateTime nowUtc)
    {
        if (tenantVersion < BillingHoldTenantVersion)
            return false;

        var hold = !tenantIsActive;
        if (hold == IsBillingHeld)
            return false;

        BillingHeldAtUtc = hold ? nowUtc : null;
        if (!hold)
            BillingHoldReleasedAtUtc = nowUtc;
        BillingHoldTenantVersion = tenantVersion ?? BillingHoldTenantVersion;
        UpdatedAtUtc = nowUtc;
        return true;
    }

    /// <summary>Hay un downgrade agendado o un upgrade esperando su cobro.</summary>
    public bool HasPlanChangeInProgress => HasPendingPlanChange();

    private bool HasPendingPlanChange() =>
        _pendingDowngrades.Any(downgrade => downgrade.Status == PendingDowngradeStatus.Scheduled)
        || _planChangeRequests.Any(request => request.Status == PlanChangeRequestStatus.AwaitingPayment);

    private void ClearScheduledVersionChange()
    {
        ScheduledVersionId = null;
        ScheduledVersionAtUtc = null;
        ScheduledByMigrationId = null;
    }

    private void ClearScheduledCancellation()
    {
        if (!CancelAtPeriodEnd)
            return;
        CancelAtPeriodEnd = false;
        CancellationScheduledAtUtc = null;
        CancellationReason = null;
    }

    /// <summary>
    /// Solicita un upgrade: SIEMPRE cobra el precio COMPLETO del plan destino
    /// (<paramref name="chargeAmountCents"/>) — nunca una diferencia prorrateada, nunca un
    /// cálculo por días restantes. El plan actual sigue vigente hasta que el pago se confirme:
    /// esto NO aplica <see cref="ChangePlan"/> — solo crea el request en AwaitingPayment. El
    /// caller (Application layer) publica el intent de cobro; recién se aplica cuando
    /// PaymentApp confirma (<see cref="CompleteUpgradeCharge"/>, que también reinicia el ciclo
    /// de facturación desde hoy) o se descarta si falla (<see cref="FailUpgradeCharge"/>).
    /// Rechaza si ya hay un upgrade AwaitingPayment (evita doble cobro por un segundo submit
    /// mientras el primero está en vuelo); si había un downgrade agendado, lo cancela — un
    /// upgrade reemplaza cualquier cambio pendiente. SUB-15: si no se paga, lo reemplazado vuelve.
    /// </summary>
    public Result RequestUpgrade(
        SubscriptionPlan newPlan,
        SubscriptionPlanVersion newPlanVersion,
        BillingCycle? newBillingCycle,
        long chargeAmountCents,
        string chargeCurrency,
        string paymentIdempotencyKey,
        Guid actorUserId,
        DateTime nowUtc,
        bool usesHostedCheckout = false,
        IReadOnlyList<PlanChangeLine>? lines = null,
        PlanChangeDiscount? discount = null
    )
    {
        if (!IsOneOf(Status, SubscriptionStatus.Trialing, SubscriptionStatus.Active))
            return Result.Failure(new Error("Subscription.InvalidTransition", $"Cannot change plan from {Status}."));

        if (newBillingCycle is not null && !newPlanVersion.SupportedBillingCycles.Contains(newBillingCycle.Value))
        {
            return Result.Failure(
                new Error(
                    "Subscription.UnsupportedBillingCycle",
                    $"Plan {newPlan.Code.Value} does not support billing cycle {newBillingCycle.Value}."
                )
            );
        }

        if (_planChangeRequests.Any(r => r.Status == PlanChangeRequestStatus.AwaitingPayment))
            return Result.Failure(
                new Error("PlanChangeRequest.PaymentInProgress", "A plan change payment is already being processed.")
            );

        var replacedDowngradeId = FindScheduledDowngrade()?.Id;
        var replacedCancellationAtUtc = CancelAtPeriodEnd ? CancellationScheduledAtUtc ?? nowUtc : (DateTime?)null;
        var replacedCancellationReason = CancelAtPeriodEnd ? CancellationReason : null;

        var cancelDowngradeResult = CancelScheduledDowngradeIfAny(nowUtc);
        if (cancelDowngradeResult.IsFailure)
            return cancelDowngradeResult;

        // Pedir upgrade implica que el usuario se queda: deshace una cancelación agendada antes.
        ClearScheduledCancellation();

        var requestResult = PlanChangeRequest.Create(
            Id,
            TenantId,
            PlanId,
            PlanVersionId,
            PlanCode,
            newPlan.Id,
            newPlanVersion.Id,
            newPlan.Code.Value,
            newBillingCycle,
            actorUserId,
            nowUtc,
            chargeAmountCents,
            chargeCurrency,
            paymentIdempotencyKey,
            usesHostedCheckout,
            discount
        );
        if (requestResult.IsFailure)
            return Result.Failure(requestResult.Error);

        if (lines is not null)
        {
            var attached = requestResult.Value.AttachLines(lines);
            if (attached.IsFailure)
                return attached;
        }

        requestResult.Value.RememberReplaced(
            replacedDowngradeId,
            replacedCancellationAtUtc,
            replacedCancellationReason
        );
        _planChangeRequests.Add(requestResult.Value);
        Touch(actorUserId, nowUtc);
        return Result.Success();
    }

    /// <summary>PaymentApp confirmó el cobro completo del upgrade — recién acá se aplica el
    /// cambio de plan (<see cref="ChangePlan"/>) Y se reinicia el ciclo de facturación desde
    /// ahora: es un ciclo completamente nuevo, no una continuación del anterior.</summary>
    public Result CompleteUpgradeCharge(
        Guid requestId,
        SubscriptionPlan toPlan,
        SubscriptionPlanVersion toPlanVersion,
        Guid saaSPaymentId,
        Guid actorUserId,
        DateTime nowUtc
    )
    {
        var request = FindPlanChangeRequestById(requestId);
        if (request is null)
            return Result.Failure(new Error("PlanChangeRequest.NotFound", "Plan change request does not exist."));

        // El cobro usó el código de un solo cobro que esperaba la renovación: no se vuelve a aplicar.
        if (request.DiscountAmountCents is > 0)
            ConsumePendingOnceDiscount(nowUtc);

        var previousCycle = BillingCycle;
        var switchResult = ChangePlan(toPlan, toPlanVersion, request.ToBillingCycle, actorUserId, nowUtc);
        if (switchResult.IsFailure)
            return switchResult;

        var effectiveCycle = request.ToBillingCycle ?? BillingCycle;
        CurrentPeriodStartUtc = nowUtc;
        CurrentPeriodEndUtc = effectiveCycle.CalculateNext(nowUtc);
        NextRenewalAtUtc = CurrentPeriodEndUtc;

        if (effectiveCycle != previousCycle)
            AddDomainEvent(
                new SubscriptionBillingCycleChangedDomainEvent(
                    TenantId,
                    Id,
                    PlanCode,
                    effectiveCycle,
                    request.ChargeAmountCents,
                    request.ChargeCurrency,
                    nowUtc,
                    CurrentPeriodEndUtc,
                    Status,
                    actorUserId,
                    nowUtc
                )
            );

        // Quien pagó su plan ya no está de prueba. Sin esto la suscripción seguía Trialing con
        // TrialEndsAtUtc puesta y el job de pruebas podía expirar una suscripción pagada.
        if (Status == SubscriptionStatus.Trialing)
        {
            Status = SubscriptionStatus.Active;
            TrialEndsAtUtc = null;
        }

        return request.MarkPaymentSucceeded(saaSPaymentId, nowUtc);
    }

    /// <summary>El cobro del upgrade falló — el plan se queda como estaba, no hay nada que
    /// revertir porque <see cref="ChangePlan"/> nunca se llamó para este request.</summary>
    /// <summary>Guarda la sesión de checkout del upgrade, para poder retomar el pago sin abrir otro.</summary>
    public Result AttachUpgradeCheckout(
        Guid requestId,
        Guid saaSPaymentId,
        string checkoutUrl,
        DateTime expiresAtUtc,
        Guid actorUserId,
        DateTime nowUtc
    )
    {
        var request = FindPlanChangeRequestById(requestId);
        if (request is null)
            return Result.Failure(new Error("PlanChangeRequest.NotFound", "Plan change request does not exist."));

        var attached = request.AttachCheckout(saaSPaymentId, checkoutUrl, expiresAtUtc);
        if (attached.IsFailure)
            return attached;

        Touch(actorUserId, nowUtc);
        return Result.Success();
    }

    /// <summary>SUB-13: libera el upgrade por redirect que se quedó sin sesión. Un off-session no se toca.</summary>
    public Result ExpireUpgradeWithoutCheckout(Guid requestId, Guid actorUserId, DateTime nowUtc)
    {
        var request = FindPlanChangeRequestById(requestId);
        if (request is null)
            return Result.Failure(new Error("PlanChangeRequest.NotFound", "Plan change request does not exist."));

        if (!request.IsHostedWithoutCheckout)
            return Result.Success();

        var expired = request.ExpireWithoutCheckout(nowUtc);
        if (expired.IsFailure)
            return expired;

        RestoreReplacedSchedule(request);
        Touch(actorUserId, nowUtc);
        return Result.Success();
    }

    /// <summary>SUB-15: la sesión del upgrade venció sin pagarse. Por la raíz, para devolver lo agendado.</summary>
    public Result ExpireUpgradeSession(Guid requestId, Guid actorUserId, DateTime nowUtc)
    {
        var request = FindPlanChangeRequestById(requestId);
        if (request is null)
            return Result.Failure(new Error("PlanChangeRequest.NotFound", "Plan change request does not exist."));

        if (request.Status != PlanChangeRequestStatus.AwaitingPayment)
            return Result.Success();

        var expired = request.Expire(nowUtc);
        if (expired.IsFailure || request.Status != PlanChangeRequestStatus.Expired)
            return expired;

        RestoreReplacedSchedule(request);
        Touch(actorUserId, nowUtc);
        return Result.Success();
    }

    public Result FailUpgradeCharge(Guid requestId, Guid saaSPaymentId, DateTime nowUtc)
    {
        var request = FindPlanChangeRequestById(requestId);
        if (request is null)
            return Result.Failure(new Error("PlanChangeRequest.NotFound", "Plan change request does not exist."));

        var failed = request.MarkPaymentFailed(saaSPaymentId, nowUtc);
        if (failed.IsFailure)
            return failed;

        RestoreReplacedSchedule(request);
        Touch(request.RequestedByUserId, nowUtc);
        return Result.Success();
    }

    // SUB-15: sin aviso, igual que al quitarlos. En una suscripción que ya no sigue activa no hay nada que agendar.
    private void RestoreReplacedSchedule(PlanChangeRequest request)
    {
        if (!IsOneOf(Status, SubscriptionStatus.Trialing, SubscriptionStatus.Active))
            return;

        if (request.ReplacedCancellationAtUtc is { } scheduledAtUtc)
        {
            CancelAtPeriodEnd = true;
            CancellationScheduledAtUtc = scheduledAtUtc;
            CancellationReason = request.ReplacedCancellationReason;
        }

        if (request.ReplacedDowngradeId is { } downgradeId)
            FindPendingDowngradeById(downgradeId)?.Reinstate(CurrentPeriodEndUtc);
    }

    /// <summary>
    /// Programa un downgrade para el fin del período actual. NUNCA cobra, NUNCA prorratea,
    /// NUNCA genera crédito ni reembolso — el cliente sigue disfrutando el plan actual hasta
    /// la próxima renovación, momento en el que el job de renovación aplica el downgrade (ver
    /// <see cref="ApplyPendingDowngrade"/>) antes de facturar, así que la renovación cobra
    /// normalmente el precio del plan nuevo. Reemplaza cualquier downgrade ya agendado (el más
    /// reciente gana). Rechaza si hay un upgrade AwaitingPayment (evita una carrera entre un
    /// cobro en vuelo y un downgrade).
    /// </summary>
    public Result RequestDowngrade(
        SubscriptionPlan newPlan,
        SubscriptionPlanVersion newPlanVersion,
        BillingCycle? newBillingCycle,
        Guid actorUserId,
        DateTime nowUtc
    )
    {
        if (!IsOneOf(Status, SubscriptionStatus.Trialing, SubscriptionStatus.Active))
            return Result.Failure(new Error("Subscription.InvalidTransition", $"Cannot change plan from {Status}."));

        if (newBillingCycle is not null && !newPlanVersion.SupportedBillingCycles.Contains(newBillingCycle.Value))
        {
            return Result.Failure(
                new Error(
                    "Subscription.UnsupportedBillingCycle",
                    $"Plan {newPlan.Code.Value} does not support billing cycle {newBillingCycle.Value}."
                )
            );
        }

        var cycleChanged = newBillingCycle is not null && newBillingCycle.Value != BillingCycle;
        if (PlanId == newPlan.Id && PlanVersionId == newPlanVersion.Id && !cycleChanged)
            return Result.Success();

        if (_planChangeRequests.Any(r => r.Status == PlanChangeRequestStatus.AwaitingPayment))
            return Result.Failure(
                new Error("PlanChangeRequest.PaymentInProgress", "A plan change payment is already being processed.")
            );

        var cancelResult = CancelScheduledDowngradeIfAny(nowUtc);
        if (cancelResult.IsFailure)
            return cancelResult;

        var requestResult = PendingDowngrade.Create(
            Id,
            TenantId,
            PlanId,
            PlanVersionId,
            PlanCode,
            newPlan.Id,
            newPlanVersion.Id,
            newPlan.Code.Value,
            newBillingCycle,
            actorUserId,
            CurrentPeriodEndUtc,
            nowUtc
        );
        if (requestResult.IsFailure)
            return Result.Failure(requestResult.Error);

        _pendingDowngrades.Add(requestResult.Value);
        Touch(actorUserId, nowUtc);

        if (cycleChanged)
            AddDomainEvent(
                new SubscriptionBillingCycleChangedDomainEvent(
                    TenantId,
                    Id,
                    PlanCode,
                    newBillingCycle!.Value,
                    ChargedAmountCents: null,
                    Currency: null,
                    CurrentPeriodEndUtc,
                    CurrentPeriodEndUtc,
                    Status,
                    actorUserId,
                    nowUtc
                )
            );

        return Result.Success();
    }

    /// <summary>Aplica un downgrade agendado cuyo período ya terminó. La llama el job de
    /// renovación, ANTES de resolver el precio y facturar — así la renovación cobra el precio
    /// del plan nuevo con normalidad. Nunca se dispara sola.</summary>
    public Result ApplyPendingDowngrade(
        Guid pendingDowngradeId,
        SubscriptionPlan toPlan,
        SubscriptionPlanVersion toPlanVersion,
        Guid actorUserId,
        DateTime nowUtc
    )
    {
        var pending = FindPendingDowngradeById(pendingDowngradeId);
        if (pending is null)
            return Result.Failure(new Error("PendingDowngrade.NotFound", "Pending downgrade does not exist."));

        if (pending.Status != PendingDowngradeStatus.Scheduled)
            return Result.Failure(
                new Error("PendingDowngrade.InvalidTransition", $"Cannot apply from {pending.Status}.")
            );

        var switchResult = ChangePlan(toPlan, toPlanVersion, pending.ToBillingCycle, actorUserId, nowUtc);
        if (switchResult.IsFailure)
            return switchResult;

        return pending.MarkApplied(nowUtc);
    }

    /// <summary>Cancela un downgrade agendado antes de que se aplique.</summary>
    public Result CancelPendingDowngrade(Guid pendingDowngradeId, Guid actorUserId, DateTime nowUtc)
    {
        var pending = FindPendingDowngradeById(pendingDowngradeId);
        if (pending is null)
            return Result.Failure(new Error("PendingDowngrade.NotFound", "Pending downgrade does not exist."));

        var result = pending.MarkCancelled(nowUtc);
        if (result.IsFailure)
            return result;

        Touch(actorUserId, nowUtc);
        return Result.Success();
    }

    private Result CancelScheduledDowngradeIfAny(DateTime nowUtc)
    {
        var scheduled = FindScheduledDowngrade();
        return scheduled is null ? Result.Success() : scheduled.MarkCancelled(nowUtc);
    }

    private PendingDowngrade? FindScheduledDowngrade()
    {
        foreach (var pending in _pendingDowngrades)
        {
            if (pending.Status == PendingDowngradeStatus.Scheduled)
                return pending;
        }

        return null;
    }

    private PendingDowngrade? FindPendingDowngradeById(Guid pendingDowngradeId)
    {
        foreach (var pending in _pendingDowngrades)
        {
            if (pending.Id == pendingDowngradeId)
                return pending;
        }

        return null;
    }

    private PlanChangeRequest? FindPlanChangeRequestById(Guid requestId)
    {
        foreach (var request in _planChangeRequests)
        {
            if (request.Id == requestId)
                return request;
        }

        return null;
    }

    /// <summary>Cancela el upgrade AwaitingPayment, si existe. Idempotente: si no hay, es Success — nada que cancelar.</summary>
    public Result<PlanChangeRequest?> CancelPendingUpgrade(Guid actorUserId, DateTime nowUtc, string? reason)
    {
        PlanChangeRequest? awaiting = null;
        foreach (var request in _planChangeRequests)
        {
            if (request.Status == PlanChangeRequestStatus.AwaitingPayment)
            {
                awaiting = request;
                break;
            }
        }

        if (awaiting is null)
            return Result.Success<PlanChangeRequest?>(null);

        var cancelled = awaiting.Cancel(actorUserId, nowUtc, reason);
        if (cancelled.IsFailure)
            return Result.Failure<PlanChangeRequest?>(cancelled.Error);

        RestoreReplacedSchedule(awaiting);
        Touch(actorUserId, nowUtc);
        return Result.Success<PlanChangeRequest?>(awaiting);
    }

    public Result MarkPastDueBecauseRenewalFailed(
        string failureCode,
        Guid actorUserId,
        DateTime nowUtc,
        bool notifiedByChargeFailedEmail = false
    )
    {
        if (Status != SubscriptionStatus.Active)
            return Result.Failure(new Error("Subscription.InvalidTransition", $"Cannot mark past due from {Status}."));

        if (string.IsNullOrWhiteSpace(failureCode))
            return Result.Failure(new Error("Subscription.InvalidFailureCode", "FailureCode is required."));

        var previous = Status;
        Status = SubscriptionStatus.PastDue;
        Touch(actorUserId, nowUtc);
        AnnounceStatusChange(
            previous,
            SubscriptionStatusChangeReason.RenewalPaymentFailed,
            actorUserId,
            nowUtc,
            failureCode,
            notifiedByChargeFailedEmail
        );
        return Result.Success();
    }

    public Result RecoverFromPastDue(Guid actorUserId, DateTime nowUtc)
    {
        if (Status != SubscriptionStatus.PastDue)
            return Result.Failure(new Error("Subscription.InvalidTransition", $"Cannot recover from {Status}."));

        var previous = Status;
        Status = SubscriptionStatus.Active;
        Touch(actorUserId, nowUtc);
        AnnounceStatusChange(previous, SubscriptionStatusChangeReason.PaymentRecovered, actorUserId, nowUtc);
        return Result.Success();
    }

    /// <summary>Al agotarse los reintentos de cobro (PastDue), se suspende de una.</summary>
    public Result SuspendAfterRetriesExhausted(Guid actorUserId, DateTime nowUtc)
    {
        if (Status != SubscriptionStatus.PastDue)
            return Result.Failure(new Error("Subscription.InvalidTransition", $"Cannot suspend from {Status}."));

        var previous = Status;
        Status = SubscriptionStatus.Suspended;
        SuspendedAtUtc = nowUtc;
        SuspensionReason = "RenewalFailed";
        Touch(actorUserId, nowUtc);
        AnnounceStatusChange(previous, SubscriptionStatusChangeReason.RenewalPaymentFailed, actorUserId, nowUtc);
        return Result.Success();
    }

    /// <summary>Solo una suscripción en prueba o activa compra add-ons o asientos, y no mientras un cambio espera su
    /// cobro: lo comprado entonces quedaría fuera de lo cobrado.</summary>
    public bool AcceptsPurchases =>
        IsOneOf(Status, SubscriptionStatus.Trialing, SubscriptionStatus.Active)
        && !_planChangeRequests.Any(request => request.Status == PlanChangeRequestStatus.AwaitingPayment);

    /// <summary>Compra directa de add-ons o asientos: toca la fila para que su RowVersion serialice dos
    /// compras simultáneas del mismo tenant (la segunda choca al guardar).</summary>
    public Result RecordPurchase(Guid actorUserId, DateTime nowUtc)
    {
        if (!AcceptsPurchases)
            return Result.Failure(
                new Error("Subscription.CannotPurchase", $"Cannot purchase while subscription is {Status}.")
            );

        Touch(actorUserId, nowUtc);
        return Result.Success();
    }

    public Result SuspendForPolicyViolation(string reason, Guid actorUserId, DateTime nowUtc)
    {
        if (!IsOneOf(Status, SubscriptionStatus.Trialing, SubscriptionStatus.Active, SubscriptionStatus.PastDue))
            return Result.Failure(new Error("Subscription.InvalidTransition", $"Cannot suspend from {Status}."));

        if (string.IsNullOrWhiteSpace(reason))
            return Result.Failure(new Error("Subscription.InvalidReason", "Reason is required."));

        var previous = Status;
        Status = SubscriptionStatus.Suspended;
        SuspendedAtUtc = nowUtc;
        SuspensionReason = reason.Length > 500 ? reason[..500] : reason;
        Touch(actorUserId, nowUtc);
        AnnounceStatusChange(previous, SubscriptionStatusChangeReason.AdminSuspended, actorUserId, nowUtc);
        return Result.Success();
    }

    public Result ReactivateAfterAdminReview(
        DateTime periodStartUtc,
        DateTime periodEndUtc,
        Guid actorUserId,
        DateTime nowUtc
    )
    {
        if (Status != SubscriptionStatus.Suspended)
            return Result.Failure(new Error("Subscription.InvalidTransition", $"Cannot reactivate from {Status}."));

        if (periodEndUtc <= periodStartUtc)
            return Result.Failure(new Error("Subscription.InvalidPeriod", "Period end must be after period start."));

        var previous = Status;
        Status = SubscriptionStatus.Active;
        SuspendedAtUtc = null;
        SuspensionReason = null;
        CurrentPeriodStartUtc = periodStartUtc;
        CurrentPeriodEndUtc = periodEndUtc;
        NextRenewalAtUtc = periodEndUtc;
        Touch(actorUserId, nowUtc);
        AnnounceStatusChange(previous, SubscriptionStatusChangeReason.AdminReactivated, actorUserId, nowUtc);
        return Result.Success();
    }

    /// <summary>Renovación/reactivación self-service tras un pago confirmado por el dueño (Expiración/
    /// Dunning, Fase 4). Válida desde los estados de lapso — PastDue/Suspended/Expired — y
    /// deja la suscripción Active con período nuevo, limpiando las marcas del lapso. A diferencia de
    /// <see cref="ReactivateAfterAdminReview"/> (solo Suspended, acción de PlatformAdmin), esta la dispara
    /// el propio tenant pagando; saca a Expired de ser terminal de forma controlada.</summary>
    public Result ReactivateAfterSelfServicePayment(
        DateTime periodStartUtc,
        DateTime periodEndUtc,
        Guid actorUserId,
        DateTime nowUtc
    )
    {
        if (!IsOneOf(Status, SubscriptionStatus.PastDue, SubscriptionStatus.Suspended, SubscriptionStatus.Expired))
            return Result.Failure(
                new Error("Subscription.InvalidTransition", $"Cannot self-service renew from {Status}.")
            );

        if (periodEndUtc <= periodStartUtc)
            return Result.Failure(new Error("Subscription.InvalidPeriod", "Period end must be after period start."));

        var previous = Status;
        Status = SubscriptionStatus.Active;
        SuspendedAtUtc = null;
        SuspensionReason = null;
        ExpiredAtUtc = null;
        CurrentPeriodStartUtc = periodStartUtc;
        CurrentPeriodEndUtc = periodEndUtc;
        NextRenewalAtUtc = periodEndUtc;
        Touch(actorUserId, nowUtc);
        AnnounceStatusChange(previous, SubscriptionStatusChangeReason.SelfServiceRenewed, actorUserId, nowUtc);
        return Result.Success();
    }

    public Result ExpireAfterSuspensionTimeout(Guid actorUserId, DateTime nowUtc)
    {
        if (Status != SubscriptionStatus.Suspended)
            return Result.Failure(new Error("Subscription.InvalidTransition", $"Cannot expire from {Status}."));

        var previous = Status;
        Status = SubscriptionStatus.Expired;
        ExpiredAtUtc = nowUtc;
        Touch(actorUserId, nowUtc);
        AnnounceStatusChange(previous, SubscriptionStatusChangeReason.SuspensionTimeout, actorUserId, nowUtc);
        return Result.Success();
    }

    public Result CancelImmediately(string reason, Guid actorUserId, DateTime nowUtc)
    {
        if (IsOneOf(Status, SubscriptionStatus.Cancelled, SubscriptionStatus.Expired))
            return Result.Failure(new Error("Subscription.InvalidTransition", $"Cannot cancel from {Status}."));

        if (string.IsNullOrWhiteSpace(reason))
            return Result.Failure(new Error("Subscription.InvalidReason", "Reason is required."));

        var previous = Status;
        Status = SubscriptionStatus.Cancelled;
        CancelledAtUtc = nowUtc;
        CancellationReason = reason.Length > 500 ? reason[..500] : reason;
        Touch(actorUserId, nowUtc);
        // Decisión del dueño (2026-11-05): la cancelación inmediata se anuncia; trial→activo y upgrade no.
        AnnounceStatusChange(previous, SubscriptionStatusChangeReason.CancellationRequested, actorUserId, nowUtc);
        return Result.Success();
    }

    /// <summary>
    /// Cancelación self-service (D7): sin reembolso y sin cortar nada ahora — el período ya está pagado, así
    /// que el acceso sigue hasta <see cref="CurrentPeriodEndUtc"/> y recién ahí expira. Idempotente.
    /// <see cref="CancelImmediately"/> queda para plataforma/soporte.
    /// </summary>
    public Result ScheduleCancellation(string reason, Guid actorUserId, DateTime nowUtc)
    {
        if (!IsOneOf(Status, SubscriptionStatus.Trialing, SubscriptionStatus.Active))
            return Result.Failure(new Error("Subscription.InvalidTransition", $"Cannot cancel from {Status}."));

        if (string.IsNullOrWhiteSpace(reason))
            return Result.Failure(new Error("Subscription.InvalidReason", "Reason is required."));

        if (CancelAtPeriodEnd)
            return Result.Success();

        CancelAtPeriodEnd = true;
        CancellationScheduledAtUtc = nowUtc;
        CancellationReason = reason.Length > 500 ? reason[..500] : reason;
        Touch(actorUserId, nowUtc);
        AnnounceStatusChange(Status, SubscriptionStatusChangeReason.CancellationScheduled, actorUserId, nowUtc);
        return Result.Success();
    }

    /// <summary>Deshace la cancelación programada antes de que llegue el fin del período. No cobra nada: el
    /// período en curso ya estaba pagado y la suscripción nunca dejó de estar activa.</summary>
    public Result ResumeCancellation(Guid actorUserId, DateTime nowUtc)
    {
        if (!CancelAtPeriodEnd)
            return Result.Failure(
                new Error("Subscription.NoScheduledCancellation", "There is no scheduled cancellation to resume.")
            );

        if (!IsOneOf(Status, SubscriptionStatus.Trialing, SubscriptionStatus.Active))
            return Result.Failure(new Error("Subscription.InvalidTransition", $"Cannot resume from {Status}."));

        CancelAtPeriodEnd = false;
        CancellationScheduledAtUtc = null;
        CancellationReason = null;
        Touch(actorUserId, nowUtc);
        AnnounceStatusChange(Status, SubscriptionStatusChangeReason.CancellationResumed, actorUserId, nowUtc);
        return Result.Success();
    }

    /// <summary>Llega el fin del período de una cancelación programada: en vez de renovar, expira. La llama el
    /// job de renovación antes de facturar.</summary>
    public Result ExpireAfterScheduledCancellation(Guid actorUserId, DateTime nowUtc)
    {
        if (!CancelAtPeriodEnd)
            return Result.Failure(
                new Error("Subscription.NoScheduledCancellation", "There is no scheduled cancellation to apply.")
            );

        if (!IsOneOf(Status, SubscriptionStatus.Trialing, SubscriptionStatus.Active))
            return Result.Failure(new Error("Subscription.InvalidTransition", $"Cannot expire from {Status}."));

        var previous = Status;
        Status = SubscriptionStatus.Expired;
        CancelledAtUtc ??= nowUtc;
        ExpiredAtUtc = nowUtc;
        Touch(actorUserId, nowUtc);
        AnnounceStatusChange(previous, SubscriptionStatusChangeReason.CancellationEnded, actorUserId, nowUtc);
        return Result.Success();
    }

    public Result ExpireAfterCancellationPeriodEnded(Guid actorUserId, DateTime nowUtc)
    {
        if (Status != SubscriptionStatus.Cancelled)
            return Result.Failure(new Error("Subscription.InvalidTransition", $"Cannot expire from {Status}."));

        var previous = Status;
        Status = SubscriptionStatus.Expired;
        ExpiredAtUtc = nowUtc;
        Touch(actorUserId, nowUtc);
        AnnounceStatusChange(previous, SubscriptionStatusChangeReason.CancellationEnded, actorUserId, nowUtc);
        return Result.Success();
    }

    /// <summary>Programa una renovación de la suscripción base. Idempotente por
    /// <paramref name="idempotencyKey"/> — un segundo intento con la misma key no crea un
    /// renewal duplicado.</summary>
    public Result BeginRenewal(string idempotencyKey, Guid actorUserId, DateTime nowUtc)
    {
        if (Status != SubscriptionStatus.Active)
            return Result.Failure(new Error("Subscription.InvalidTransition", $"Cannot begin renewal from {Status}."));

        if (FindRenewalByKey(idempotencyKey) is not null)
            return Result.Success();

        var newPeriodEndUtc = BillingCycle.CalculateNext(CurrentPeriodEndUtc);
        var renewalResult = TenantSubscriptionRenewal.Schedule(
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

    /// <summary>Programa el primer cobro real de una suscripción recién convertida de
    /// Trialing a Active (activación self-service, antes de que termine el trial). A
    /// diferencia de <see cref="BeginRenewal"/> (que avanza a un período NUEVO a partir de
    /// uno ya vigente), esto cobra por el período que <see cref="ConvertTrialToActive"/>
    /// acaba de fijar como vigente — llamar a este método sin haber convertido antes el
    /// trial deja el período mal facturado.</summary>
    public Result BeginActivationCharge(string idempotencyKey, Guid actorUserId, DateTime nowUtc)
    {
        if (Status != SubscriptionStatus.Active)
            return Result.Failure(
                new Error("Subscription.InvalidTransition", $"Cannot begin activation charge from {Status}.")
            );

        if (FindRenewalByKey(idempotencyKey) is not null)
            return Result.Success();

        var renewalResult = TenantSubscriptionRenewal.Schedule(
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

    /// <summary>Aplica una renovación exitosa: avanza el período de la suscripción base al
    /// que quedó agendado en el renewal. No toca seats ni add-ons.</summary>
    public Result CompleteRenewal(Guid renewalId, string? externalPaymentReference, Guid actorUserId, DateTime nowUtc)
    {
        var renewal = FindRenewalById(renewalId);
        if (renewal is null)
            return Result.Failure(new Error("Subscription.RenewalNotFound", "Renewal does not exist."));

        var succeeded = CompleteRenewalAttempt(renewal, externalPaymentReference, nowUtc);
        if (succeeded.IsFailure)
            return succeeded;

        if (Status != SubscriptionStatus.Active)
            return Result.Failure(new Error("Subscription.InvalidTransition", $"Cannot apply renewal while {Status}."));

        CurrentPeriodStartUtc = renewal.PeriodStartUtc;
        CurrentPeriodEndUtc = renewal.PeriodEndUtc;
        NextRenewalAtUtc = renewal.PeriodEndUtc;
        Touch(actorUserId, nowUtc);
        return Result.Success();
    }

    /// <summary>Registra el fallo de una renovación. Si <paramref name="willRetry"/> es
    /// false agota los reintentos y transiciona la suscripción a PastDue.
    ///
    /// No confía ciegamente en <paramref name="willRetry"/>: se lo sobreescribe a false (y por
    /// lo tanto se fuerza PastDue) cuando el failureCode es conocido como permanente, o cuando
    /// el renewal ya agotó <see cref="RenewalRetryPolicy.MaxRetryAttempts"/> reintentos propios — esto
    /// cubre el caso en que PaymentApp reporta WillRetry=true de forma incorrecta.</summary>
    public Result FailRenewal(
        Guid renewalId,
        string failureCode,
        string failureReason,
        bool willRetry,
        DateTime? nextRetryAtUtc,
        Guid actorUserId,
        DateTime nowUtc,
        bool notifiedByChargeFailedEmail = false
    )
    {
        var renewal = FindRenewalById(renewalId);
        if (renewal is null)
            return Result.Failure(new Error("Subscription.RenewalNotFound", "Renewal does not exist."));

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

        return effectiveWillRetry
            ? Result.Success()
            : MarkPastDueBecauseRenewalFailed(failureCode, actorUserId, nowUtc, notifiedByChargeFailedEmail);
    }

    private static Result CompleteRenewalAttempt(
        TenantSubscriptionRenewal renewal,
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
        TenantSubscriptionRenewal renewal,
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

    /// <summary>Busca una renovación por su idempotency key — útil para el flujo de prepago, donde el caller
    /// necesita el renewal recién creado por <see cref="BeginRenewal"/> para completarlo en la misma unidad.</summary>
    public TenantSubscriptionRenewal? FindRenewalByIdempotencyKey(string idempotencyKey) =>
        FindRenewalByKey(idempotencyKey);

    /// <summary>La clave ya la tiene un renewal de otro período (activaciones viejas usaban la clave de renovación).</summary>
    public bool IsRenewalKeyUsedByAnotherPeriod(string idempotencyKey) =>
        FindRenewalByKey(idempotencyKey) is { } renewal && renewal.PeriodStartUtc != CurrentPeriodEndUtc;

    /// <summary>
    /// Un pago manual saldó la renovación: cancela las renovaciones automáticas que seguían abiertas y
    /// devuelve las claves de todas las que no se cobraron, para que PaymentApp deje de reintentarlas.
    /// </summary>
    public IReadOnlyList<string> SettleUnpaidRenewals(string? settlingKey, Guid actorUserId, DateTime nowUtc)
    {
        var unpaidKeys = new List<string>();
        foreach (var renewal in _renewals)
        {
            if (renewal.IdempotencyKey == settlingKey || !IsUnpaid(renewal))
                continue;

            if (renewal.IsAwaitingPayment)
                renewal.CancelAutomaticCharge();
            unpaidKeys.Add(renewal.IdempotencyKey);
        }

        if (unpaidKeys.Count > 0)
            Touch(actorUserId, nowUtc);
        return unpaidKeys;
    }

    /// <summary>
    /// Período vencido hace más de <paramref name="tolerance"/> sin renovarse ni reintento en curso: el cobro
    /// nunca salió (evento perdido, clave vieja) y la oficina seguía usando el sistema sin pagar.
    /// </summary>
    public bool IsRenewalOverdue(TimeSpan tolerance, DateTime nowUtc)
    {
        if (Status != SubscriptionStatus.Active || CancelAtPeriodEnd || CurrentPeriodEndUtc + tolerance > nowUtc)
            return false;

        foreach (var renewal in _renewals)
        {
            // PaymentApp todavía lo reintenta: se deja terminar el dunning normal.
            if (renewal.Status == RenewalStatus.RetryScheduled && renewal.NextRetryAtUtc > nowUtc - tolerance)
                return false;
        }

        return true;
    }

    /// <summary>Suspende por renovación vencida. Devuelve las claves de cobro que ya no deben reintentarse.</summary>
    public Result<IReadOnlyList<string>> SuspendBecauseRenewalOverdue(
        TimeSpan tolerance,
        Guid actorUserId,
        DateTime nowUtc
    )
    {
        if (!IsRenewalOverdue(tolerance, nowUtc))
            return Result.Failure<IReadOnlyList<string>>(
                new Error("Subscription.RenewalNotOverdue", "The renewal is not overdue.")
            );

        var previous = Status;
        Status = SubscriptionStatus.Suspended;
        SuspendedAtUtc = nowUtc;
        SuspensionReason = "RenewalOverdue";
        // Desde acá se vuelve pagando a mano: un cobro automático tardío ya no reactivaría la cuenta.
        var stoppedKeys = SettleUnpaidRenewals(null, actorUserId, nowUtc);
        Touch(actorUserId, nowUtc);
        AnnounceStatusChange(previous, SubscriptionStatusChangeReason.RenewalOverdue, actorUserId, nowUtc);
        return Result.Success(stoppedKeys);
    }

    // Failed también cuenta: Subscription ya se rindió, pero PaymentApp podía seguir reintentando.
    private static bool IsUnpaid(TenantSubscriptionRenewal renewal) =>
        renewal.IsAwaitingPayment || renewal.Status == RenewalStatus.Failed;

    private TenantSubscriptionRenewal? FindRenewalByKey(string idempotencyKey)
    {
        foreach (var renewal in _renewals)
        {
            if (renewal.IdempotencyKey == idempotencyKey)
                return renewal;
        }

        return null;
    }

    private TenantSubscriptionRenewal? FindRenewalById(Guid renewalId)
    {
        foreach (var renewal in _renewals)
        {
            if (renewal.Id == renewalId)
                return renewal;
        }

        return null;
    }

    private static Result EnsureTenant(Guid tenantId) =>
        tenantId == Guid.Empty
            ? Result.Failure(new Error("Subscription.InvalidTenant", "TenantId is required."))
            : Result.Success();

    private static bool IsOneOf(SubscriptionStatus value, params SubscriptionStatus[] candidates)
    {
        foreach (var candidate in candidates)
        {
            if (value == candidate)
                return true;
        }

        return false;
    }

    /// <summary>
    /// Un aviso por caso de uso: si ya hay uno pendiente (PastDue → Suspended en el mismo cobro fallido), se funde
    /// con él y conserva el estado de partida, el motivo y el código de fallo del primero.
    /// </summary>
    private void AnnounceStatusChange(
        SubscriptionStatus previous,
        SubscriptionStatusChangeReason reason,
        Guid actorUserId,
        DateTime nowUtc,
        string? failureCode = null,
        bool notifiedByChargeFailedEmail = false
    )
    {
        SubscriptionStatusChangedDomainEvent? pending = null;
        var others = new List<IDomainEvent>();
        foreach (var domainEvent in DomainEvents)
        {
            if (domainEvent is SubscriptionStatusChangedDomainEvent statusChanged)
                pending = statusChanged;
            else
                others.Add(domainEvent);
        }

        if (pending is not null)
        {
            ClearDomainEvents();
            foreach (var other in others)
                AddDomainEvent(other);
            previous = pending.PreviousStatus;
            reason = pending.Reason;
            failureCode ??= pending.FailureCode;
            notifiedByChargeFailedEmail |= pending.NotifiedByChargeFailedEmail;
        }

        AddDomainEvent(
            new SubscriptionStatusChangedDomainEvent(
                TenantId,
                Id,
                previous,
                Status,
                reason,
                CancelAtPeriodEnd ? CurrentPeriodEndUtc : null,
                failureCode,
                actorUserId == Guid.Empty ? pending?.ActorUserId : actorUserId,
                notifiedByChargeFailedEmail,
                nowUtc
            )
        );
    }

    private void Touch(Guid actorUserId, DateTime nowUtc)
    {
        UpdatedAtUtc = nowUtc;
        UpdatedBy = actorUserId;
    }
}
