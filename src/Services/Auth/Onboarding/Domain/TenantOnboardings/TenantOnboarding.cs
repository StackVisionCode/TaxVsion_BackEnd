using BuildingBlocks.Domain;
using BuildingBlocks.Results;
using BuildingBlocks.TimeZones;
using TaxVision.Auth.Domain.Common;
using TaxVision.Auth.Onboarding.Domain.ValueObjects;

namespace TaxVision.Auth.Onboarding.Domain.TenantOnboardings;

/// <summary>
/// Proceso de alta pago-primero (PayFlow): selección → pago → registro → provisioning → tenant
/// operativo. No es tenant-owned (hereda <see cref="BaseEntity"/>, no <c>AggregateRoot</c>): existe
/// antes de que el tenant real exista, así que el <see cref="TenantId"/> que guarda es solo la
/// referencia de negocio al tenant creado — no el discriminador de multi-tenencia — y por eso no
/// participa del filtro global fail-closed ni del drenado de domain events de AuthDbContext. Los
/// eventos de integración cross-servicio (OnboardingPaymentSucceeded, TenantOnboardingCompleted,
/// etc.) los publican explícitamente los handlers de Application en las fases 8/9/12/13/15 del
/// plan, igual que ya hace <c>SetRolePermissionsHandler</c> con <c>RolePermissionsChangedIntegrationEvent</c>.
/// <para>
/// Auditoría F10 — implicación práctica de lo anterior: esta clase NO soporta
/// <c>AggregateRoot.AddDomainEvent</c>, así que no hay forma de emitir un domain event *interno*
/// (in-process, sin cruzar servicios) desde una transición de estado. Si algún día hace falta uno
/// (p.ej. para actualizar una proyección local en Auth cuando cambia el status), hay que publicarlo
/// explícitamente en el handler de Application que invoca la transición — mismo patrón que ya usan
/// los integration events de arriba, ver <c>CompleteOnboardingRegistrationHandler</c> como ejemplo.
/// </para>
/// </summary>
public sealed class TenantOnboarding : BaseEntity
{
    private readonly List<OnboardingCodeReservation> _codeReservations = [];

    private TenantOnboarding() { }

    public string FirstName { get; private set; } = default!;
    public string LastName { get; private set; } = default!;
    public string Email { get; private set; } = default!;
    public DateTime EmailVerifiedAtUtc { get; private set; }
    public string? Phone { get; private set; }
    public Guid PlanId { get; private set; }

    /// <summary>Ciclo de facturación elegido por el comprador ("Monthly"/"Yearly"). Auth es passthrough:
    /// no interpreta el valor; lo lleva a Subscription (pricing + activación) y PaymentApp (cobro), que
    /// lo parsean. Default "Monthly".</summary>
    public string BillingCycle { get; private set; } = "Monthly";

    /// <summary>2026-10-16: el comprador marcó "renovación automática" en el checkout del landing.
    /// Viaja hasta <c>ActivateFromOnboardingHandler</c> (Subscription) para materializar un
    /// <c>TenantBillingPreference</c> en modo Automatic con el mandate que Stripe ya guardó via
    /// <c>SetupFutureUsage=off_session</c>. Default false: comportamiento Manual (previo al fix).</summary>
    public bool AutoRenewRequested { get; private set; }

    // D-65 (PW-23): lo que vio y desde dónde aceptó el cobro automático; null si no lo eligió.
    public string? AutoRenewConsentText { get; private set; }
    public string? AutoRenewConsentIpAddress { get; private set; }
    public string? AutoRenewConsentUserAgent { get; private set; }

    public AutoRenewConsent? AutoRenewConsent =>
        AutoRenewRequested
            ? new AutoRenewConsent(AutoRenewConsentText, AutoRenewConsentIpAddress, AutoRenewConsentUserAgent)
            : null;

    public TenantOnboardingStatus Status { get; private set; }

    public Guid? PaymentId { get; private set; }
    public string? PaymentStatus { get; private set; }
    public string? PaymentReference { get; private set; }
    public DateTime? PaymentCompletedAtUtc { get; private set; }

    /// <summary>Reintentos de pago sobre este onboarding tras un fallo (distinto de RetryAttempt, que
    /// cuenta reintentos de PROVISIONING). Lo incrementa ReopenForPaymentRetry; acota cuántas veces el
    /// comprador puede reintentar el cobro sin empezar de cero.</summary>
    public int PaymentRetryCount { get; private set; }

    /// <summary>Inicio del último checkout reabierto; el vencimiento se mide desde aquí (o desde la creación).</summary>
    public DateTime? CheckoutStartedAtUtc { get; private set; }

    /// <summary>Ciclos que se pueden contratar desde el alta.</summary>
    public static readonly IReadOnlyList<string> SelfServeBillingCycles = ["Monthly", "Yearly"];

    // Gift/Referral: desglose comercial calculado por la reserva secuencial (apilada) en Growth.
    // Se congela antes del checkout. Null hasta que se aplica al menos un código; FullyCovered = neto 0.
    public long? GrossAmountCents { get; private set; }
    public long? TotalDiscountCents { get; private set; }
    public long? NetAmountCents { get; private set; }
    public string? Currency { get; private set; }
    public bool FullyCovered { get; private set; }
    public IReadOnlyCollection<OnboardingCodeReservation> CodeReservations => _codeReservations;

    /// <summary>Cuántas veces se renovaron las reservas de código (cada renovación usa referencias de pago nuevas).</summary>
    public int PricingGeneration { get; private set; }

    public string? RegistrationTokenHash { get; private set; }
    public Guid? RegistrationTokenReference { get; private set; }
    public DateTime? RegistrationTokenExpiresAtUtc { get; private set; }
    public DateTime? RegistrationTokenUsedAtUtc { get; private set; }

    /// <summary>Cuándo se dio por enviado el email "completa tu oficina": envío inmediato del carril
    /// $0, o publicación del sweeper para el carril pagado. Null = pendiente (el sweeper lo enviará al
    /// vencer la ventana, si sigue en RegistrationPending). Garantiza exactamente un email por onboarding.</summary>
    public DateTime? RegistrationEmailSentAtUtc { get; private set; }

    /// <summary>PayFlow (Fase 11) — FileId del recibo PDF en CloudStorage, guardado bajo
    /// <c>PlatformTenant.Id</c> (Documents Fase 10). Poblado por OnboardingReceiptGenerationCompletedConsumer.</summary>
    public Guid? ReceiptFileId { get; private set; }

    public string? OfficeName { get; private set; }
    public string? RequestedSubdomain { get; private set; }

    /// <summary>Zona IANA del navegador al registrarse, ya validada. Opcional: null (ausente o
    /// inválida) hace que la oficina nazca en UTC; nunca bloquea el registro.</summary>
    public string? TimeZoneId { get; private set; }

    /// <summary>PRC-08: idioma del registro en el landing (<c>en</c> | <c>es</c>); el recibo del alta sale en él.
    /// Null si el landing no lo mandó: el recibo cae a inglés.</summary>
    public string? Language { get; private set; }

    public Guid? TermsVersionId { get; private set; }
    public string? TermsContentHash { get; private set; }
    public DateTime? TermsAcceptedAtUtc { get; private set; }
    public string? AcceptedFromIp { get; private set; }
    public string? UserAgent { get; private set; }

    /// <summary>Referencia de negocio al Tenant creado por la Saga — NO el discriminador multi-tenant.</summary>
    public Guid? TenantId { get; private set; }

    [UserReference(UserReferenceKind.Provenance)]
    public Guid? UserId { get; private set; }
    public Guid? SubscriptionId { get; private set; }

    public DateTime CreatedAtUtc { get; private set; }

    /// <summary>Inicio del último intento de preparación; cada reintento lo renueva.</summary>
    public DateTime? ProvisioningStartedAtUtc { get; private set; }
    public DateTime? RegistrationCompletedAtUtc { get; private set; }
    public byte[] RowVersion { get; private set; } = [];

    public TenantProvisioningStep CurrentStep { get; private set; } = TenantProvisioningStep.None;
    public TenantProvisioningStep? FailedStep { get; private set; }
    public string? FailureCode { get; private set; }
    public string? FailureReason { get; private set; }

    /// <summary>PayFlow (Fase 17) — cuenta los reintentos automáticos programados para el fallo
    /// actual. No se resetea durante el retry automático; el admin lo reinicia explícitamente con
    /// <see cref="ResetRetryState"/> cuando hace un fresh start manual.</summary>
    public int RetryAttempt { get; private set; }

    /// <summary>PayFlow (Fase 17) — próximo intento de reintento automático programado por
    /// <c>OnboardingRetryScheduler</c>. Null si no hay reintento pendiente (fallo permanente, o
    /// esperando acción manual).</summary>
    public DateTime? NextRetryAtUtc { get; private set; }

    public static Result<TenantOnboarding> Create(
        string email,
        DateTime emailVerifiedAtUtc,
        Guid planId,
        string firstName,
        string lastName,
        string? phone,
        DateTime nowUtc,
        string? billingCycle = null,
        bool autoRenewRequested = false,
        string? browserTimeZoneId = null,
        string? language = null,
        AutoRenewConsent? autoRenewConsent = null,
        OnboardingTermsAcceptance? termsAcceptance = null
    )
    {
        var normalizedEmail = email?.Trim().ToLowerInvariant() ?? string.Empty;
        if (normalizedEmail.Length == 0 || !normalizedEmail.Contains('@'))
            return Result.Failure<TenantOnboarding>(new Error("Onboarding.Email", "A valid email is required."));

        if (planId == Guid.Empty)
            return Result.Failure<TenantOnboarding>(new Error("Onboarding.Plan", "A plan is required."));

        if (string.IsNullOrWhiteSpace(firstName) || string.IsNullOrWhiteSpace(lastName))
            return Result.Failure<TenantOnboarding>(
                new Error("Onboarding.Name", "First name and last name are required.")
            );

        // Opcional; si viene, el mismo E.164 que el resto de los teléfonos.
        string? signupPhone = null;
        if (!string.IsNullOrWhiteSpace(phone))
        {
            var parsed = PhoneNumber.Create(phone);
            if (parsed.IsFailure)
                return Result.Failure<TenantOnboarding>(new Error("Onboarding.Phone", "Phone number is invalid."));
            signupPhone = parsed.Value.Value;
        }

        // Solo los ciclos que vende el alta; un valor editado en la URL no entra.
        var cycle = string.IsNullOrWhiteSpace(billingCycle)
            ? "Monthly"
            : SelfServeBillingCycles.FirstOrDefault(sold =>
                string.Equals(sold, billingCycle.Trim(), StringComparison.OrdinalIgnoreCase)
            );
        if (cycle is null)
            return Result.Failure<TenantOnboarding>(
                new Error("Onboarding.InvalidBillingCycle", "Choose a monthly or yearly billing cycle.")
            );

        var consent = autoRenewRequested ? autoRenewConsent?.Normalized() : null;
        return Result.Success(
            new TenantOnboarding
            {
                Email = normalizedEmail,
                EmailVerifiedAtUtc = emailVerifiedAtUtc,
                PlanId = planId,
                BillingCycle = cycle,
                AutoRenewRequested = autoRenewRequested,
                AutoRenewConsentText = consent?.Text,
                AutoRenewConsentIpAddress = consent?.IpAddress,
                AutoRenewConsentUserAgent = consent?.UserAgent,
                FirstName = firstName.Trim(),
                LastName = lastName.Trim(),
                Phone = signupPhone,
                Status = TenantOnboardingStatus.PendingPayment,
                CurrentStep = TenantProvisioningStep.None,
                CreatedAtUtc = nowUtc,
                // P7: la zona del navegador desde el alta; el recibo del pago sale antes del registro.
                TimeZoneId = IanaTimeZone.TryNormalize(browserTimeZoneId, out var browserZone) ? browserZone : null,
                Language = SignupLanguage(language),
                // PW-24 (D-20): los Términos quedan aceptados antes del pago.
                TermsVersionId = termsAcceptance?.TermsVersionId,
                TermsContentHash = termsAcceptance?.ContentHash,
                TermsAcceptedAtUtc = termsAcceptance is null ? null : nowUtc,
                AcceptedFromIp = termsAcceptance?.CleanIp,
                UserAgent = termsAcceptance?.CleanUserAgent,
            }
        );
    }

    // en | es; otro idioma cae a inglés y sin dato queda null.
    private static string? SignupLanguage(string? language) =>
        string.IsNullOrWhiteSpace(language) ? null
        : language.Trim().StartsWith("es", StringComparison.OrdinalIgnoreCase) ? "es"
        : "en";

    /// <summary>El descuento recurrente del alta (el primer código de N meses o para siempre); null si no hay.</summary>
    public OnboardingRecurringDiscount? RecurringDiscount() =>
        _codeReservations
            .OrderBy(reservation => reservation.Order)
            .Select(r => r.Recurring)
            .FirstOrDefault(r => r is not null);

    public Result MarkPaymentProcessing(Guid paymentId, string paymentReference)
    {
        if (paymentId == Guid.Empty || string.IsNullOrWhiteSpace(paymentReference))
            return Result.Failure(new Error("Onboarding.PaymentReference", "A payment id and reference are required."));

        if (Status == TenantOnboardingStatus.PaymentProcessing && PaymentId == paymentId)
            return Result.Success();

        if (Status != TenantOnboardingStatus.PendingPayment)
            return Result.Failure(InvalidTransition());

        PaymentId = paymentId;
        PaymentReference = paymentReference;
        PaymentStatus = "Processing";
        Status = TenantOnboardingStatus.PaymentProcessing;
        return Result.Success();
    }

    /// <summary>Gift/Referral: congela el desglose comercial (bruto/descuento/neto) y las reservas de
    /// código apiladas ANTES del checkout. Válido solo en PendingPayment. Idempotente: si ya se aplicó
    /// (hay reservas), es no-op — un reintento del checkout no re-reserva. <c>FullyCovered = neto 0</c>.</summary>
    public Result ApplyOnboardingPricing(
        long grossCents,
        long totalDiscountCents,
        long netCents,
        string currency,
        IReadOnlyList<OnboardingCodeReservationInput> reservations,
        DateTime nowUtc
    )
    {
        if (Status != TenantOnboardingStatus.PendingPayment)
            return Result.Failure(InvalidTransition());

        if (_codeReservations.Count > 0)
            return Result.Success(); // Ya aplicado (replay del checkout); no re-reservar.

        if (grossCents < 0 || totalDiscountCents < 0 || netCents < 0)
            return Result.Failure(new Error("Onboarding.InvalidAmount", "Amounts cannot be negative."));
        if (totalDiscountCents > grossCents)
            return Result.Failure(new Error("Onboarding.DiscountExceedsGross", "Discount cannot exceed gross."));
        if (grossCents - totalDiscountCents != netCents)
            return Result.Failure(new Error("Onboarding.InvalidNet", "Net must equal gross minus discount."));

        var sumReservations = reservations?.Sum(r => r.DiscountCents) ?? 0;
        if (sumReservations != totalDiscountCents)
            return Result.Failure(
                new Error("Onboarding.AdjustmentMismatch", "Sum of reservations must equal the total discount.")
            );

        GrossAmountCents = grossCents;
        TotalDiscountCents = totalDiscountCents;
        NetAmountCents = netCents;
        Currency = currency;
        FullyCovered = netCents == 0;

        var order = 0;
        foreach (var r in reservations ?? [])
            _codeReservations.Add(
                new OnboardingCodeReservation(
                    Id,
                    r.CodeReservationId,
                    r.BenefitType,
                    r.Code,
                    r.DiscountCents,
                    r.SnapshotHash,
                    order++,
                    nowUtc,
                    r.ExpiresAtUtc,
                    r.PaymentReferenceId,
                    r.Recurring,
                    r.CodeDisplay
                )
            );

        return Result.Success();
    }

    /// <summary>Precio de lista para el recibo; null sin descuento (el recibo muestra solo lo cobrado).</summary>
    public long? ReceiptGrossAmountCents() => TotalDiscountCents is > 0 ? GrossAmountCents : null;

    /// <summary>Las filas de descuento del recibo, en el orden en que se aplicaron.</summary>
    public IReadOnlyList<OnboardingReceiptDiscount> ReceiptDiscounts() =>
        [
            .. _codeReservations
                .Where(reservation => reservation.DiscountCents > 0)
                .OrderBy(reservation => reservation.Order)
                .Select(reservation => new OnboardingReceiptDiscount(
                    reservation.ReceiptLabel(),
                    reservation.DiscountCents,
                    reservation.ReceiptTerms()
                )),
        ];

    public bool HasExpiredCodeReservations(DateTime nowUtc) => _codeReservations.Any(r => r.IsExpired(nowUtc));

    /// <summary>
    /// Reintento del pago con alguna reserva vencida: la reemplaza por la reservada de nuevo con los mismos códigos.
    /// El neto ya está fijado en el pago, así que el descuento debe ser idéntico; si cambió o falta un código, el
    /// comprador debe volver a empezar (<c>Onboarding.CodeNoLongerAvailable</c>) y no se cobra.
    /// </summary>
    public Result RenewCodeReservations(IReadOnlyList<OnboardingCodeReservationInput> renewed, DateTime nowUtc)
    {
        if (Status != TenantOnboardingStatus.PendingPayment)
            return Result.Failure(InvalidTransition());

        if (!HasExpiredCodeReservations(nowUtc))
            return Result.Failure(
                new Error("Onboarding.ReservationsStillValid", "The code reservations are still valid.")
            );

        var current = _codeReservations.OrderBy(r => r.Order).ToList();
        var sameCodes =
            renewed.Count == current.Count
            && current
                .Zip(renewed)
                .All(pair =>
                    pair.First.BenefitType == pair.Second.BenefitType
                    && pair.First.DiscountCents == pair.Second.DiscountCents
                );
        if (!sameCodes)
            return Result.Failure(
                new Error("Onboarding.CodeNoLongerAvailable", "The discount code is no longer available.")
            );

        _codeReservations.Clear();
        var order = 0;
        foreach (var r in renewed)
            _codeReservations.Add(
                new OnboardingCodeReservation(
                    Id,
                    r.CodeReservationId,
                    r.BenefitType,
                    r.Code,
                    r.DiscountCents,
                    r.SnapshotHash,
                    order++,
                    nowUtc,
                    r.ExpiresAtUtc,
                    r.PaymentReferenceId,
                    r.Recurring,
                    r.CodeDisplay
                )
            );
        PricingGeneration++;
        return Result.Success();
    }

    /// <summary>Carril $0 (cubierto 100% por código): pasa de PendingPayment a PaymentCompleted SIN pago
    /// (no PaymentApp, no Stripe). Requiere haber aplicado un pricing con neto 0. Idempotente.</summary>
    public Result MarkFullyCoveredByCode(DateTime nowUtc)
    {
        if (Status == TenantOnboardingStatus.PaymentCompleted && FullyCovered)
            return Result.Success();

        if (Status != TenantOnboardingStatus.PendingPayment)
            return Result.Failure(InvalidTransition());

        if (!FullyCovered || NetAmountCents is not 0)
            return Result.Failure(
                new Error("Onboarding.NotFullyCovered", "The onboarding is not fully covered by a code.")
            );

        PaymentStatus = "CoveredByCode";
        PaymentCompletedAtUtc = nowUtc;
        Status = TenantOnboardingStatus.PaymentCompleted;
        return Result.Success();
    }

    public Result MarkPaymentCompleted(string paymentReference, DateTime paidAtUtc)
    {
        if (string.IsNullOrWhiteSpace(paymentReference))
            return Result.Failure(new Error("Onboarding.PaymentReference", "A payment reference is required."));

        if (Status == TenantOnboardingStatus.PaymentCompleted && PaymentReference == paymentReference)
            return Result.Success();

        // Cobro de este mismo checkout que llegó después del vencimiento: el dinero gana.
        var paidAfterExpiry = Status == TenantOnboardingStatus.Expired && PaymentReference == paymentReference;
        if (Status != TenantOnboardingStatus.PaymentProcessing && !paidAfterExpiry)
            return Result.Failure(InvalidTransition());

        if (paymentReference != PaymentReference)
            return Result.Failure(
                new Error(
                    "Onboarding.PaymentReferenceMismatch",
                    "Payment reference does not match the pending checkout."
                )
            );

        PaymentStatus = "Succeeded";
        PaymentCompletedAtUtc = paidAtUtc;
        Status = TenantOnboardingStatus.PaymentCompleted;
        return Result.Success();
    }

    /// <summary>Carril pagado SIN código: <see cref="ApplyOnboardingPricing"/> (que congela bruto/neto)
    /// solo corre cuando se aplica un código, así que en el carril normal el monto realmente cobrado nunca
    /// vivía en el aggregate — solo en el evento de pago, de un solo uso. Lo persiste UNA vez (bruto = neto =
    /// cobrado, descuento 0) para que el recibo se pueda REGENERAR (resend admin, reconcile) con el monto
    /// real y no en cero. No-op si el desglose ya existe (código aplicado) o si no hay monto (carril $0).</summary>
    public void RecordSettledAmount(long amountPaidCents, string currency)
    {
        if (NetAmountCents is not null || amountPaidCents <= 0)
            return;

        GrossAmountCents = amountPaidCents;
        TotalDiscountCents = 0;
        NetAmountCents = amountPaidCents;
        Currency ??= currency;
    }

    public Result MarkPaymentFailed(string reason)
    {
        if (Status != TenantOnboardingStatus.PaymentProcessing)
            return Result.Failure(InvalidTransition());

        PaymentStatus = "Failed";
        FailureReason = reason;
        Status = TenantOnboardingStatus.PaymentFailed;
        return Result.Success();
    }

    /// <summary>Reabre un onboarding con pago fallido para reintentar el cobro (PaymentFailed →
    /// PendingPayment), respetando el tope de intentos y la ventana desde la creación. El siguiente
    /// checkout reusa el mismo SaaSPayment del lado de PaymentApp (con provider key por intento), así
    /// que no hay doble cobro.</summary>
    public Result ReopenForPaymentRetry(DateTime nowUtc, int maxRetries, TimeSpan window)
    {
        if (Status != TenantOnboardingStatus.PaymentFailed)
            return Result.Failure(InvalidTransition());

        if (PaymentRetryCount >= maxRetries)
            return Result.Failure(
                new Error("Onboarding.PaymentRetryExhausted", "The maximum number of payment retries has been reached.")
            );

        if (nowUtc - CreatedAtUtc > window)
            return Result.Failure(
                new Error("Onboarding.PaymentRetryWindowExpired", "The window to retry this payment has expired.")
            );

        PaymentRetryCount++;
        PaymentStatus = null;
        FailureReason = null;
        CheckoutStartedAtUtc = nowUtc;
        Status = TenantOnboardingStatus.PendingPayment;
        return Result.Success();
    }

    public Result SetRegistrationToken(RegistrationTokenHash hash, DateTime expiresAtUtc, Guid? tokenReference = null)
    {
        if (Status != TenantOnboardingStatus.PaymentCompleted)
            return Result.Failure(InvalidTransition());

        RegistrationTokenHash = hash.Value;
        RegistrationTokenReference = tokenReference;
        RegistrationTokenExpiresAtUtc = expiresAtUtc;
        Status = TenantOnboardingStatus.RegistrationPending;
        return Result.Success();
    }

    /// <summary>OBF-3.1 — rescate admin de un onboarding huérfano. Reemite el token (nueva referencia Redis
    /// + nuevo hash + nueva expiración), limpia la marca de email enviado para que el nuevo publish pueda
    /// correr, y rejuvenece <c>CreatedAtUtc</c> al momento del rescate: así el sweeper de expiración no lo
    /// vuelve a mandar a Expired antes de que el cliente alcance a usar el link. Solo aplica cuando hubo
    /// pago cobrado — fail-closed si no hay <c>PaymentCompletedAtUtc</c>, porque sin dinero no hay nada
    /// que rescatar.</summary>
    public Result AdminRegenerateRegistrationToken(
        RegistrationTokenHash hash,
        DateTime expiresAtUtc,
        Guid tokenReference,
        DateTime nowUtc
    )
    {
        if (PaymentCompletedAtUtc is null)
            return Result.Failure(
                new Error("Onboarding.NoPayment", "Cannot regenerate the registration token without a settled payment.")
            );

        if (!IsAwaitingRegistration)
            return Result.Failure(InvalidTransition());

        RegistrationTokenHash = hash.Value;
        RegistrationTokenReference = tokenReference;
        RegistrationTokenExpiresAtUtc = expiresAtUtc;
        RegistrationTokenUsedAtUtc = null;
        RegistrationEmailSentAtUtc = null;
        Status = TenantOnboardingStatus.RegistrationPending;
        CreatedAtUtc = nowUtc;
        return Result.Success();
    }

    /// <summary>Marca el email "completa tu oficina" como enviado (envío inmediato del carril $0, o
    /// publicación del sweeper). Idempotente: un segundo intento es no-op exitoso. Requiere que el
    /// token de registro ya exista — nunca se marca antes del pago liquidado.</summary>
    public Result MarkRegistrationEmailSent(DateTime nowUtc)
    {
        if (RegistrationEmailSentAtUtc is not null)
            return Result.Success();

        if (RegistrationTokenHash is null)
            return Result.Failure(
                new Error("Onboarding.RegistrationEmailNotReady", "The registration token has not been issued yet.")
            );

        RegistrationEmailSentAtUtc = nowUtc;
        return Result.Success();
    }

    /// <summary>PayFlow (Fase 11) — idempotente: un replay del mismo FileId (reentrega del evento
    /// DocumentGenerationCompleted) no falla. No hay restricción de Status: el recibo puede llegar
    /// en cualquier punto posterior a PaymentCompleted.</summary>
    public Result SetReceiptFileId(Guid fileId)
    {
        if (fileId == Guid.Empty)
            return Result.Failure(new Error("Onboarding.ReceiptFileId", "A receipt file id is required."));

        if (ReceiptFileId == fileId)
            return Result.Success();

        ReceiptFileId = fileId;
        return Result.Success();
    }

    /// <summary>F3-03 (SP-07): cuánto vive el enlace anónimo del recibo que va en el correo.</summary>
    public static readonly TimeSpan ReceiptLinkLifetime = TimeSpan.FromDays(30);

    /// <summary>El plazo cuenta desde el pago; sin pago registrado, desde el alta.</summary>
    public bool IsReceiptLinkExpired(DateTime nowUtc) =>
        nowUtc - (PaymentCompletedAtUtc ?? CreatedAtUtc) > ReceiptLinkLifetime;

    public Result StartProvisioning(
        string officeName,
        string requestedSubdomain,
        Guid termsVersionId,
        string termsContentHash,
        string acceptedFromIp,
        string userAgent,
        DateTime nowUtc,
        string? timeZoneId = null
    )
    {
        if (Status != TenantOnboardingStatus.RegistrationPending)
            return Result.Failure(InvalidTransition());

        if (RegistrationTokenUsedAtUtc is not null)
            return Result.Failure(new Error("Onboarding.TokenUsed", "The registration token was already used."));

        if (RegistrationTokenExpiresAtUtc is null || nowUtc >= RegistrationTokenExpiresAtUtc)
            return Result.Failure(new Error("Onboarding.TokenExpired", "The registration token has expired."));

        if (string.IsNullOrWhiteSpace(officeName) || string.IsNullOrWhiteSpace(requestedSubdomain))
            return Result.Failure(
                new Error("Onboarding.RegistrationDetails", "Office name and subdomain are required.")
            );

        OfficeName = officeName.Trim();
        RequestedSubdomain = requestedSubdomain.Trim();
        // Sugerencia del navegador: se guarda solo si es IANA válida; si no, se descarta sin error.
        TimeZoneId = IanaTimeZone.TryNormalize(timeZoneId, out var normalizedTimeZoneId) ? normalizedTimeZoneId : null;
        // PW-24: si ya aceptó esta versión antes de pagar, queda esa aceptación (fecha, IP y navegador).
        if (TermsVersionId != termsVersionId || TermsAcceptedAtUtc is null)
        {
            TermsVersionId = termsVersionId;
            TermsContentHash = termsContentHash;
            TermsAcceptedAtUtc = nowUtc;
            AcceptedFromIp = acceptedFromIp;
            UserAgent = userAgent;
        }
        ProvisioningStartedAtUtc = nowUtc;
        Status = TenantOnboardingStatus.Provisioning;
        CurrentStep = TenantProvisioningStep.Tenant;
        return Result.Success();
    }

    public Result SetTenantCreated(Guid tenantId)
    {
        if (tenantId == Guid.Empty)
            return Result.Failure(new Error("Onboarding.TenantId", "A tenant id is required."));

        if (TenantId == tenantId)
            return Result.Success();

        if (!IsProvisioningAtStep(TenantProvisioningStep.Tenant))
            return Result.Failure(InvalidTransition());

        TenantId = tenantId;
        CurrentStep = TenantProvisioningStep.TenantAdmin;
        return Result.Success();
    }

    public Result SetTenantAdminCreated(Guid userId)
    {
        if (userId == Guid.Empty)
            return Result.Failure(new Error("Onboarding.UserId", "A user id is required."));

        if (UserId == userId)
            return Result.Success();

        if (!IsProvisioningAtStep(TenantProvisioningStep.TenantAdmin))
            return Result.Failure(InvalidTransition());

        UserId = userId;
        CurrentStep = TenantProvisioningStep.Subscription;
        return Result.Success();
    }

    public Result SetSubscriptionActivated(Guid subscriptionId)
    {
        if (subscriptionId == Guid.Empty)
            return Result.Failure(new Error("Onboarding.SubscriptionId", "A subscription id is required."));

        if (SubscriptionId == subscriptionId)
            return Result.Success();

        if (!IsProvisioningAtStep(TenantProvisioningStep.Subscription))
            return Result.Failure(InvalidTransition());

        SubscriptionId = subscriptionId;
        CurrentStep = TenantProvisioningStep.CloudStorage;
        return Result.Success();
    }

    /// <summary>Avanza los pasos sin identidad propia (CloudStorage/Subdomain/Defaults).</summary>
    public Result MarkStepCompleted(TenantProvisioningStep step)
    {
        if (step is TenantProvisioningStep.None or TenantProvisioningStep.Completed)
            return Result.Failure(
                new Error("Onboarding.InvalidStep", "That step cannot be marked completed directly.")
            );

        var next = NextStep(step);
        if (CurrentStep == next)
            return Result.Success();

        if (!IsProvisioningAtStep(step))
            return Result.Failure(InvalidTransition());

        CurrentStep = next;
        return Result.Success();
    }

    public Result MarkProvisioningFailed(TenantProvisioningStep failedStep, string failureCode, string failureReason)
    {
        if (Status != TenantOnboardingStatus.Provisioning)
            return Result.Failure(InvalidTransition());

        FailedStep = failedStep;
        FailureCode = failureCode;
        FailureReason = failureReason;
        NextRetryAtUtc = null;
        Status = TenantOnboardingStatus.ProvisioningFailed;
        return Result.Success();
    }

    /// <summary>Null si no está cobrada o ya terminó (oficina lista, devuelta o cancelada).</summary>
    public PaidSignUpStage? PaidStageAt(DateTime nowUtc)
    {
        if (PaymentCompletedAtUtc is null)
            return null;

        return Status switch
        {
            TenantOnboardingStatus.Expired => PaidSignUpStage.LinkExpired,
            TenantOnboardingStatus.RegistrationPending when RegistrationTokenExpiresAtUtc <= nowUtc =>
                PaidSignUpStage.LinkExpired,
            TenantOnboardingStatus.PaymentCompleted or TenantOnboardingStatus.RegistrationPending =>
                PaidSignUpStage.WaitingForCustomer,
            TenantOnboardingStatus.Provisioning or TenantOnboardingStatus.ProvisioningFailed =>
                PaidSignUpStage.SettingUp,
            TenantOnboardingStatus.ManualReview => PaidSignUpStage.NeedsReview,
            _ => null,
        };
    }

    /// <summary>Código del fallo de una preparación que dejó de avanzar sin avisar.</summary>
    public const string ProvisioningStalledCode = "Onboarding.ProvisioningStalled";

    /// <summary>Los pasos tardan segundos: pasado este plazo, la confirmación que se esperaba no va a llegar.</summary>
    public static readonly TimeSpan ProvisioningStalledAfter = TimeSpan.FromMinutes(15);

    /// <summary>La convierte en un fallo del paso actual, para que tenga los mismos reintentos y la misma
    /// revisión manual que cualquier otro.</summary>
    public Result MarkProvisioningStalled(DateTime nowUtc)
    {
        var stalled =
            Status == TenantOnboardingStatus.Provisioning
            && nowUtc - ProvisioningStartedAtUtc >= ProvisioningStalledAfter;
        return stalled
            ? MarkProvisioningFailed(
                CurrentStep,
                ProvisioningStalledCode,
                "The setup stopped at this step without reporting a result."
            )
            : Result.Failure(InvalidTransition());
    }

    /// <summary>El dueño usa una referencia de un solo uso (su contraseña): ese paso no se puede repetir.</summary>
    public static bool IsRepeatable(TenantProvisioningStep step) =>
        step
            is TenantProvisioningStep.Tenant
                or TenantProvisioningStep.Subscription
                or TenantProvisioningStep.CloudStorage
                or TenantProvisioningStep.Subdomain
                or TenantProvisioningStep.Defaults;

    private bool IsProvisioningHalted =>
        Status is TenantOnboardingStatus.ProvisioningFailed or TenantOnboardingStatus.ManualReview;

    public bool CanResumeProvisioning => IsProvisioningHalted && FailedStep is { } step && IsRepeatable(step);

    /// <summary>El subdominio y el plan solo cambian algo si falló la oficina o la suscripción.</summary>
    public bool CanCorrectProvisioningInputs =>
        IsProvisioningHalted && FailedStep is TenantProvisioningStep.Tenant or TenantProvisioningStep.Subscription;

    public bool CanForceComplete =>
        IsProvisioningHalted && TenantId is not null && UserId is not null && SubscriptionId is not null;

    /// <summary>Cobrado y todavía sin empezar a preparar la oficina.</summary>
    public bool CanReissueRegistrationLink => PaymentCompletedAtUtc is not null && IsAwaitingRegistration;

    /// <summary>Hay un cobro real y la oficina no llegó a quedar lista.</summary>
    public bool CanBeRefunded =>
        PaymentId is not null && PaymentStatus == "Succeeded" && (IsProvisioningHalted || IsAwaitingRegistration);

    private bool IsAwaitingRegistration =>
        Status
            is TenantOnboardingStatus.PaymentCompleted
                or TenantOnboardingStatus.RegistrationPending
                or TenantOnboardingStatus.Expired;

    /// <summary>PayFlow (Fase 17) — programa el próximo reintento automático de un fallo transient.
    /// Solo válido mientras el fallo sigue vivo (ProvisioningFailed); no cambia el Status ni consume
    /// intento: el contador avanza cuando el comando de retry se despacha realmente.</summary>
    public Result ScheduleRetry(DateTime nextRetryAtUtc)
    {
        if (Status != TenantOnboardingStatus.ProvisioningFailed)
            return Result.Failure(InvalidTransition());

        NextRetryAtUtc = nextRetryAtUtc;
        return Result.Success();
    }

    /// <summary>Marks that a due automatic retry command was dispatched while preserving the failure
    /// context required by the Saga to rebuild the failed step. The timestamp works as a visibility
    /// timeout: if the command is not consumed, the scheduler may dispatch it again later, consuming
    /// another bounded automatic attempt instead of retrying forever.</summary>
    public Result MarkRetryDispatched(DateTime retryVisibleAgainAtUtc)
    {
        if (Status != TenantOnboardingStatus.ProvisioningFailed)
            return Result.Failure(InvalidTransition());

        if (FailedStep is null || string.IsNullOrWhiteSpace(FailureCode))
        {
            return Result.Failure(
                new Error("Onboarding.RetryNotReady", "The onboarding does not have a retryable failure.")
            );
        }

        RetryAttempt++;
        NextRetryAtUtc = retryVisibleAgainAtUtc;
        return Result.Success();
    }

    /// <summary>Deja el onboarding "limpio" (borra FailedStep/FailureCode/FailureReason) mientras el
    /// paso reintentado está en vuelo. A propósito NO toca <see cref="RetryAttempt"/>/
    /// <see cref="NextRetryAtUtc"/>: <see cref="MarkRetryDispatched"/> ya consumió el intento y,
    /// si el reintento vuelve a fallar,
    /// <see cref="MarkProvisioningFailed"/> corre otra vez y <c>OnboardingRetryScheduler</c> necesita
    /// que <see cref="RetryAttempt"/> siga acumulando para la cadencia escalonada (5min/15min/1h) —
    /// resetearlo acá lo dejaría reintentando cada 5 minutos para siempre. Para un resume manual del
    /// admin (fresh start real), el caller debe llamar <see cref="ResetRetryState"/> antes.</summary>
    public Result ResumeProvisioning(DateTime nowUtc)
    {
        // ManualReview también puede resumirse: es el mismo fallo que ProvisioningFailed, solo que
        // ya fue derivado a un humano (por FailureClassifier Permanent, o por el retry scheduler tras
        // agotar los 3 intentos). El admin decide si de verdad ya no aplica (force-complete/refund) o
        // si corrigió lo que hacía falta y puede reintentar.
        if (Status is not (TenantOnboardingStatus.ProvisioningFailed or TenantOnboardingStatus.ManualReview))
            return Result.Failure(InvalidTransition());

        FailedStep = null;
        FailureCode = null;
        FailureReason = null;
        ProvisioningStartedAtUtc = nowUtc;
        Status = TenantOnboardingStatus.Provisioning;
        return Result.Success();
    }

    /// <summary>PayFlow (Fase 17) — acción explícita del admin (resume/update-and-resume manual):
    /// descarta el conteo de reintentos automáticos acumulado, como si el fallo fuera nuevo. Se llama
    /// ANTES de <see cref="ResumeProvisioning"/> en el flujo admin — nunca desde el retry scheduler
    /// automático.</summary>
    public Result ResetRetryState()
    {
        if (Status is not (TenantOnboardingStatus.ProvisioningFailed or TenantOnboardingStatus.ManualReview))
            return Result.Failure(InvalidTransition());

        RetryAttempt = 0;
        NextRetryAtUtc = null;
        return Result.Success();
    }

    /// <summary>PayFlow (Fase 17) — corrige el subdominio y/o plan antes de reintentar un paso
    /// Tenant/Subscription cuyo fallo fue causado por un dato de entrada inválido (subdominio ya
    /// tomado, plan despublicado). Solo válido mientras el fallo sigue vivo; no avanza el Status —
    /// el caller debe llamar <see cref="ResumeProvisioning"/> después.</summary>
    public Result UpdateProvisioningInputs(string? subdomain, Guid? planId)
    {
        if (Status is not (TenantOnboardingStatus.ProvisioningFailed or TenantOnboardingStatus.ManualReview))
            return Result.Failure(InvalidTransition());

        if (subdomain is not null)
        {
            if (string.IsNullOrWhiteSpace(subdomain))
                return Result.Failure(new Error("Onboarding.RegistrationDetails", "Subdomain cannot be blank."));

            RequestedSubdomain = subdomain.Trim();
        }

        if (planId is not null)
        {
            if (planId == Guid.Empty)
                return Result.Failure(new Error("Onboarding.Plan", "A plan is required."));

            PlanId = planId.Value;
        }

        return Result.Success();
    }

    public Result MarkManualReview(string reason)
    {
        if (Status != TenantOnboardingStatus.ProvisioningFailed)
            return Result.Failure(InvalidTransition());

        FailureReason = reason;
        NextRetryAtUtc = null;
        Status = TenantOnboardingStatus.ManualReview;
        return Result.Success();
    }

    /// <summary>PayFlow (Fase 17) — cierre administrativo excepcional: el operador confirma que
    /// Tenant/TenantAdmin/Subscription ya existen (los 3 pasos con identidad real) y que los pasos
    /// restantes (CloudStorage/Subdomain/Defaults, ninguno M2M — ver doc-comments de sus handlers)
    /// no ameritan seguir bloqueando el onboarding. A diferencia de <see cref="MarkCompleted"/> no
    /// exige <c>CurrentStep == Completed</c> — por eso es una acción administrativa explícita, nunca
    /// automática.</summary>
    public Result AdminForceComplete(string reason, DateTime nowUtc)
    {
        if (Status is not (TenantOnboardingStatus.ProvisioningFailed or TenantOnboardingStatus.ManualReview))
            return Result.Failure(InvalidTransition());

        if (TenantId is null || UserId is null || SubscriptionId is null)
        {
            return Result.Failure(
                new Error(
                    "Onboarding.ForceCompleteIncomplete",
                    "Cannot force-complete: Tenant, TenantAdmin, and Subscription must all exist first."
                )
            );
        }

        FailureReason = reason;
        NextRetryAtUtc = null;
        CurrentStep = TenantProvisioningStep.Completed;
        RegistrationCompletedAtUtc = nowUtc;
        Status = TenantOnboardingStatus.Completed;
        return Result.Success();
    }

    public Result MarkCompleted(DateTime nowUtc)
    {
        if (Status == TenantOnboardingStatus.Completed)
            return Result.Success();

        if (Status != TenantOnboardingStatus.Provisioning || CurrentStep != TenantProvisioningStep.Completed)
            return Result.Failure(InvalidTransition());

        RegistrationCompletedAtUtc = nowUtc;
        Status = TenantOnboardingStatus.Completed;
        return Result.Success();
    }

    public Result ConsumeRegistrationToken(DateTime nowUtc)
    {
        if (RegistrationTokenUsedAtUtc is not null)
            return Result.Success();

        if (RegistrationTokenHash is null)
            return Result.Failure(new Error("Onboarding.NoToken", "No registration token has been issued yet."));

        RegistrationTokenUsedAtUtc = nowUtc;
        return Result.Success();
    }

    public Result Cancel(string reason)
    {
        if (
            Status
            is not (
                TenantOnboardingStatus.PendingPayment
                or TenantOnboardingStatus.PaymentProcessing
                or TenantOnboardingStatus.PaymentFailed
            )
        )
            return Result.Failure(InvalidTransition());

        FailureReason = reason;
        Status = TenantOnboardingStatus.Cancelled;
        return Result.Success();
    }

    public Result MarkExpired()
    {
        if (Status == TenantOnboardingStatus.Expired)
            return Result.Success(); // idempotente: el sweeper puede llegar dos veces.

        if (
            Status
            is not (
                TenantOnboardingStatus.PendingPayment
                or TenantOnboardingStatus.PaymentProcessing
                or TenantOnboardingStatus.RegistrationPending
            )
        )
            return Result.Failure(InvalidTransition());

        Status = TenantOnboardingStatus.Expired;
        return Result.Success();
    }

    public Result MarkRefunded(string reason)
    {
        if (!CanBeRefunded)
            return Result.Failure(InvalidTransition());

        FailureReason = reason;
        Status = TenantOnboardingStatus.Refunded;
        return Result.Success();
    }

    private bool IsProvisioningAtStep(TenantProvisioningStep step) =>
        Status == TenantOnboardingStatus.Provisioning && CurrentStep == step;

    private static TenantProvisioningStep NextStep(TenantProvisioningStep step) =>
        step switch
        {
            TenantProvisioningStep.Tenant => TenantProvisioningStep.TenantAdmin,
            TenantProvisioningStep.TenantAdmin => TenantProvisioningStep.Subscription,
            TenantProvisioningStep.Subscription => TenantProvisioningStep.CloudStorage,
            TenantProvisioningStep.CloudStorage => TenantProvisioningStep.Subdomain,
            TenantProvisioningStep.Subdomain => TenantProvisioningStep.Defaults,
            TenantProvisioningStep.Defaults => TenantProvisioningStep.Completed,
            _ => step,
        };

    private static Error InvalidTransition() =>
        new("Onboarding.InvalidState", "The onboarding is not in a state that allows this operation.");
}
