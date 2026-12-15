using TaxVision.Auth.Onboarding.Domain.TenantOnboardings;
using TaxVision.Auth.Onboarding.Domain.ValueObjects;

namespace TaxVision.Auth.Tests.Onboarding;

/// <summary>PayFlow Fase 4 — ciclo de vida del agregado TenantOnboarding.</summary>
public sealed class TenantOnboardingTests
{
    private static readonly DateTime Now = DateTime.UtcNow;

    private static TenantOnboarding Valid() =>
        TenantOnboarding
            .Create("owner@castillotax.com", Now, Guid.NewGuid(), "Carlos", "Castillo", "+1 809-555-0100", Now)
            .Value;

    private static RegistrationTokenHash ValidHash() => RegistrationTokenHash.Create(new string('a', 64)).Value;

    private static TenantOnboarding AtPaymentProcessing()
    {
        var onboarding = Valid();
        onboarding.MarkPaymentProcessing(Guid.NewGuid(), "cs_test_123");
        return onboarding;
    }

    private static TenantOnboarding AtPaymentCompleted()
    {
        var onboarding = AtPaymentProcessing();
        onboarding.MarkPaymentCompleted("cs_test_123", Now);
        return onboarding;
    }

    private static TenantOnboarding AtRegistrationPending()
    {
        var onboarding = AtPaymentCompleted();
        onboarding.SetRegistrationToken(ValidHash(), Now.AddHours(72));
        return onboarding;
    }

    // PRC-08: el idioma del registro en el landing queda en en o es; sin dato, null (el recibo cae a inglés).
    [Theory]
    [InlineData("es", "es")]
    [InlineData("ES-mx", "es")]
    [InlineData("en", "en")]
    [InlineData("fr", "en")]
    [InlineData(null, null)]
    [InlineData("  ", null)]
    public void Create_keeps_the_signup_language(string? sent, string? kept)
    {
        var onboarding = TenantOnboarding
            .Create("owner@castillotax.com", Now, Guid.NewGuid(), "Carlos", "Castillo", null, Now, language: sent)
            .Value;

        Assert.Equal(kept, onboarding.Language);
    }

    [Theory]
    [InlineData("(305) 555-0199", "+13055550199")]
    [InlineData("+52 55 1234 5678", "+525512345678")]
    [InlineData("  ", null)]
    [InlineData(null, null)]
    public void Create_keeps_the_phone_in_E164(string? sent, string? kept)
    {
        var onboarding = TenantOnboarding
            .Create("owner@castillotax.com", Now, Guid.NewGuid(), "Carlos", "Castillo", sent, Now)
            .Value;

        Assert.Equal(kept, onboarding.Phone);
    }

    [Theory]
    [InlineData("+1 305 555")]
    [InlineData("call me")]
    public void Create_rejects_a_phone_that_cannot_exist(string phone)
    {
        var result = TenantOnboarding.Create(
            "owner@castillotax.com",
            Now,
            Guid.NewGuid(),
            "Carlos",
            "Castillo",
            phone,
            Now
        );

        Assert.Equal("Onboarding.Phone", result.Error.Code);
    }

    [Fact]
    public void AdminRegenerateRegistrationToken_rescues_an_expired_onboarding_that_already_paid()
    {
        var onboarding = AtRegistrationPending();
        onboarding.MarkRegistrationEmailSent(Now);
        Assert.True(onboarding.MarkExpired().IsSuccess);
        Assert.Equal(TenantOnboardingStatus.Expired, onboarding.Status);

        var newHash = RegistrationTokenHash.Create(new string('b', 64)).Value;
        var newReference = Guid.NewGuid();
        var later = Now.AddHours(24);

        var result = onboarding.AdminRegenerateRegistrationToken(newHash, later.AddDays(7), newReference, later);

        Assert.True(result.IsSuccess);
        Assert.Equal(TenantOnboardingStatus.RegistrationPending, onboarding.Status);
        Assert.Equal(newHash.Value, onboarding.RegistrationTokenHash);
        Assert.Equal(newReference, onboarding.RegistrationTokenReference);
        Assert.Null(onboarding.RegistrationEmailSentAtUtc); // limpio para que el publish siguiente pueda marcar
        Assert.Null(onboarding.RegistrationTokenUsedAtUtc);
        Assert.Equal(later, onboarding.CreatedAtUtc); // rejuvenecido, el sweeper ya no lo tumba
    }

    [Fact]
    public void AdminRegenerateRegistrationToken_fails_when_the_onboarding_never_paid()
    {
        var onboarding = Valid(); // Status = PendingPayment, sin pago

        var result = onboarding.AdminRegenerateRegistrationToken(
            ValidHash(),
            Now.AddDays(7),
            Guid.NewGuid(),
            Now.AddHours(1)
        );

        Assert.True(result.IsFailure);
        Assert.Equal("Onboarding.NoPayment", result.Error.Code);
    }

    [Fact]
    public void MarkRegistrationEmailSent_stamps_the_timestamp_and_is_idempotent()
    {
        var onboarding = AtRegistrationPending();

        var first = onboarding.MarkRegistrationEmailSent(Now);
        var stamped = onboarding.RegistrationEmailSentAtUtc;
        var second = onboarding.MarkRegistrationEmailSent(Now.AddMinutes(10));

        Assert.True(first.IsSuccess);
        Assert.Equal(Now, stamped);
        Assert.True(second.IsSuccess);
        Assert.Equal(Now, onboarding.RegistrationEmailSentAtUtc);
    }

    [Fact]
    public void MarkRegistrationEmailSent_fails_before_the_registration_token_is_issued()
    {
        var onboarding = AtPaymentCompleted();

        var result = onboarding.MarkRegistrationEmailSent(Now);

        Assert.True(result.IsFailure);
        Assert.Equal("Onboarding.RegistrationEmailNotReady", result.Error.Code);
        Assert.Null(onboarding.RegistrationEmailSentAtUtc);
    }

    private static TenantOnboarding AtPaymentFailed()
    {
        var onboarding = AtPaymentProcessing();
        onboarding.MarkPaymentFailed("Your card was declined.");
        return onboarding;
    }

    [Fact]
    public void ReopenForPaymentRetry_moves_a_failed_onboarding_back_to_pending_and_counts_the_attempt()
    {
        var onboarding = AtPaymentFailed();

        var result = onboarding.ReopenForPaymentRetry(Now, maxRetries: 3, window: TimeSpan.FromHours(72));

        Assert.True(result.IsSuccess);
        Assert.Equal(TenantOnboardingStatus.PendingPayment, onboarding.Status);
        Assert.Equal(1, onboarding.PaymentRetryCount);
    }

    [Theory]
    [InlineData(null, "Monthly")]
    [InlineData("yearly", "Yearly")]
    [InlineData(" Monthly ", "Monthly")]
    public void Create_stores_only_the_cycles_the_signup_sells(string? requested, string stored)
    {
        var onboarding = TenantOnboarding
            .Create("owner@castillotax.com", Now, Guid.NewGuid(), "Carlos", "Castillo", null, Now, requested)
            .Value;

        Assert.Equal(stored, onboarding.BillingCycle);
    }

    [Theory]
    [InlineData("Weekly")]
    [InlineData("Custom")]
    [InlineData("Quarterly")]
    public void Create_rejects_a_cycle_edited_in_the_url(string requested)
    {
        var result = TenantOnboarding.Create(
            "owner@castillotax.com",
            Now,
            Guid.NewGuid(),
            "Carlos",
            "Castillo",
            null,
            Now,
            requested
        );

        Assert.True(result.IsFailure);
        Assert.Equal("Onboarding.InvalidBillingCycle", result.Error.Code);
    }

    [Fact]
    public void ReopenForPaymentRetry_records_when_the_new_checkout_started()
    {
        var onboarding = AtPaymentFailed();
        var retryAt = Now.AddHours(2);

        Assert.True(onboarding.ReopenForPaymentRetry(retryAt, 3, TimeSpan.FromHours(72)).IsSuccess);

        // El vencimiento se mide desde aquí, no desde la creación.
        Assert.Equal(retryAt, onboarding.CheckoutStartedAtUtc);
    }

    [Fact]
    public void MarkPaymentCompleted_completes_an_expired_onboarding_when_its_payment_arrives_late()
    {
        var onboarding = AtPaymentProcessing();
        Assert.True(onboarding.MarkExpired().IsSuccess);

        var result = onboarding.MarkPaymentCompleted(onboarding.PaymentReference!, Now);

        // Hubo cobro de este mismo checkout: el dinero gana sobre el vencimiento.
        Assert.True(result.IsSuccess);
        Assert.Equal(TenantOnboardingStatus.PaymentCompleted, onboarding.Status);
        Assert.Equal(Now, onboarding.PaymentCompletedAtUtc);
    }

    [Fact]
    public void MarkPaymentCompleted_rejects_a_late_payment_of_another_checkout_on_an_expired_onboarding()
    {
        var onboarding = AtPaymentProcessing();
        Assert.True(onboarding.MarkExpired().IsSuccess);

        var result = onboarding.MarkPaymentCompleted("another-reference", Now);

        Assert.True(result.IsFailure);
        Assert.Equal(TenantOnboardingStatus.Expired, onboarding.Status);
    }

    [Fact]
    public void ReopenForPaymentRetry_fails_when_the_onboarding_is_not_payment_failed()
    {
        var onboarding = AtPaymentProcessing();

        var result = onboarding.ReopenForPaymentRetry(Now, 3, TimeSpan.FromHours(72));

        Assert.True(result.IsFailure);
        Assert.Equal(TenantOnboardingStatus.PaymentProcessing, onboarding.Status);
    }

    [Fact]
    public void ReopenForPaymentRetry_fails_once_the_attempt_cap_is_reached()
    {
        var onboarding = AtPaymentFailed();
        for (var i = 0; i < 3; i++)
        {
            Assert.True(onboarding.ReopenForPaymentRetry(Now, 3, TimeSpan.FromHours(72)).IsSuccess);
            onboarding.MarkPaymentProcessing(Guid.NewGuid(), Guid.NewGuid().ToString("N"));
            onboarding.MarkPaymentFailed("declined");
        }

        var result = onboarding.ReopenForPaymentRetry(Now, 3, TimeSpan.FromHours(72));

        Assert.True(result.IsFailure);
        Assert.Equal("Onboarding.PaymentRetryExhausted", result.Error.Code);
        Assert.Equal(3, onboarding.PaymentRetryCount);
    }

    [Fact]
    public void ReopenForPaymentRetry_fails_after_the_window_expires()
    {
        var onboarding = AtPaymentFailed();

        var result = onboarding.ReopenForPaymentRetry(Now.AddHours(100), 3, TimeSpan.FromHours(72));

        Assert.True(result.IsFailure);
        Assert.Equal("Onboarding.PaymentRetryWindowExpired", result.Error.Code);
    }

    private static TenantOnboarding AtProvisioning() => AtProvisioningAtStep(TenantProvisioningStep.Tenant, out _);

    private static TenantOnboarding AtProvisioningAtStep(TenantProvisioningStep step, out TenantOnboarding onboarding)
    {
        onboarding = AtRegistrationPending();
        onboarding.StartProvisioning(
            "Castillo Tax Services",
            "castillotax",
            Guid.NewGuid(),
            new string('b', 64),
            "203.0.113.10",
            "Mozilla/5.0",
            Now
        );

        switch (step)
        {
            case TenantProvisioningStep.TenantAdmin:
                onboarding.SetTenantCreated(Guid.NewGuid());
                break;
            case TenantProvisioningStep.Subscription:
                onboarding.SetTenantCreated(Guid.NewGuid());
                onboarding.SetTenantAdminCreated(Guid.NewGuid());
                break;
            case TenantProvisioningStep.CloudStorage:
                onboarding.SetTenantCreated(Guid.NewGuid());
                onboarding.SetTenantAdminCreated(Guid.NewGuid());
                onboarding.SetSubscriptionActivated(Guid.NewGuid());
                break;
        }

        return onboarding;
    }

    private static TenantOnboarding AtReadyToComplete()
    {
        var onboarding = AtProvisioningAtStep(TenantProvisioningStep.CloudStorage, out _);
        onboarding.MarkStepCompleted(TenantProvisioningStep.CloudStorage);
        onboarding.MarkStepCompleted(TenantProvisioningStep.Subdomain);
        onboarding.MarkStepCompleted(TenantProvisioningStep.Defaults);
        return onboarding;
    }

    // ---------- Create ----------

    [Fact]
    public void Create_succeeds_with_valid_data_and_starts_pending_payment()
    {
        var result = TenantOnboarding.Create(
            "owner@castillotax.com",
            Now,
            Guid.NewGuid(),
            "Carlos",
            "Castillo",
            "+1 809-555-0100",
            Now
        );

        Assert.True(result.IsSuccess);
        var onboarding = result.Value;
        Assert.Equal("owner@castillotax.com", onboarding.Email);
        Assert.Equal(TenantOnboardingStatus.PendingPayment, onboarding.Status);
        Assert.Equal(TenantProvisioningStep.None, onboarding.CurrentStep);
    }

    [Fact]
    public void Create_normalizes_email_and_trims_names()
    {
        var result = TenantOnboarding.Create(
            "  OWNER@Castillotax.com  ",
            Now,
            Guid.NewGuid(),
            "  Carlos  ",
            "  Castillo  ",
            null,
            Now
        );

        Assert.True(result.IsSuccess);
        Assert.Equal("owner@castillotax.com", result.Value.Email);
        Assert.Equal("Carlos", result.Value.FirstName);
        Assert.Equal("Castillo", result.Value.LastName);
        Assert.Null(result.Value.Phone);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-an-email")]
    public void Create_rejects_invalid_email(string email)
    {
        var result = TenantOnboarding.Create(email, Now, Guid.NewGuid(), "Carlos", "Castillo", null, Now);

        Assert.True(result.IsFailure);
        Assert.Equal("Onboarding.Email", result.Error.Code);
    }

    [Fact]
    public void Create_rejects_empty_plan()
    {
        var result = TenantOnboarding.Create("owner@castillotax.com", Now, Guid.Empty, "Carlos", "Castillo", null, Now);

        Assert.True(result.IsFailure);
        Assert.Equal("Onboarding.Plan", result.Error.Code);
    }

    [Fact]
    public void Create_rejects_missing_names()
    {
        var result = TenantOnboarding.Create("owner@castillotax.com", Now, Guid.NewGuid(), "", "Castillo", null, Now);

        Assert.True(result.IsFailure);
        Assert.Equal("Onboarding.Name", result.Error.Code);
    }

    // ---------- MarkPaymentProcessing ----------

    [Fact]
    public void MarkPaymentProcessing_transitions_from_pending_payment()
    {
        var onboarding = Valid();
        var paymentId = Guid.NewGuid();

        var result = onboarding.MarkPaymentProcessing(paymentId, "cs_test_123");

        Assert.True(result.IsSuccess);
        Assert.Equal(TenantOnboardingStatus.PaymentProcessing, onboarding.Status);
        Assert.Equal(paymentId, onboarding.PaymentId);
        Assert.Equal("Processing", onboarding.PaymentStatus);
    }

    [Fact]
    public void MarkPaymentProcessing_rejects_empty_ids()
    {
        var onboarding = Valid();

        var result = onboarding.MarkPaymentProcessing(Guid.Empty, "cs_test_123");

        Assert.True(result.IsFailure);
        Assert.Equal("Onboarding.PaymentReference", result.Error.Code);
    }

    [Fact]
    public void MarkPaymentProcessing_is_idempotent_for_the_same_payment_id()
    {
        var onboarding = AtPaymentProcessing();
        var paymentId = onboarding.PaymentId!.Value;

        var result = onboarding.MarkPaymentProcessing(paymentId, "cs_test_123");

        Assert.True(result.IsSuccess);
        Assert.Equal(TenantOnboardingStatus.PaymentProcessing, onboarding.Status);
    }

    [Fact]
    public void MarkPaymentProcessing_rejects_wrong_state()
    {
        var onboarding = AtPaymentCompleted();

        var result = onboarding.MarkPaymentProcessing(Guid.NewGuid(), "cs_test_456");

        Assert.True(result.IsFailure);
        Assert.Equal("Onboarding.InvalidState", result.Error.Code);
    }

    // ---------- MarkPaymentCompleted ----------

    [Fact]
    public void MarkPaymentCompleted_transitions_from_payment_processing()
    {
        var onboarding = AtPaymentProcessing();

        var result = onboarding.MarkPaymentCompleted("cs_test_123", Now);

        Assert.True(result.IsSuccess);
        Assert.Equal(TenantOnboardingStatus.PaymentCompleted, onboarding.Status);
        Assert.Equal("Succeeded", onboarding.PaymentStatus);
        Assert.Equal(Now, onboarding.PaymentCompletedAtUtc);
    }

    [Fact]
    public void MarkPaymentCompleted_is_idempotent_for_the_same_reference()
    {
        var onboarding = AtPaymentCompleted();

        var result = onboarding.MarkPaymentCompleted("cs_test_123", Now.AddSeconds(5));

        Assert.True(result.IsSuccess);
        Assert.Equal(TenantOnboardingStatus.PaymentCompleted, onboarding.Status);
    }

    [Fact]
    public void MarkPaymentCompleted_rejects_reference_mismatch()
    {
        var onboarding = AtPaymentProcessing();

        var result = onboarding.MarkPaymentCompleted("cs_test_DIFFERENT", Now);

        Assert.True(result.IsFailure);
        Assert.Equal("Onboarding.PaymentReferenceMismatch", result.Error.Code);
    }

    [Fact]
    public void MarkPaymentCompleted_rejects_wrong_state()
    {
        var onboarding = Valid();

        var result = onboarding.MarkPaymentCompleted("cs_test_123", Now);

        Assert.True(result.IsFailure);
        Assert.Equal("Onboarding.InvalidState", result.Error.Code);
    }

    // ---------- RecordSettledAmount ----------

    [Fact]
    public void RecordSettledAmount_persists_the_paid_amount_when_no_code_froze_the_breakdown()
    {
        // Carril pagado sin código: el desglose nunca se congeló, así que el monto vivía solo en el evento.
        var onboarding = AtPaymentCompleted();
        Assert.Null(onboarding.NetAmountCents);

        onboarding.RecordSettledAmount(4999, "USD");

        // Bruto = neto = lo cobrado, descuento 0 → un recibo regenerado (resend/reconcile) sale con el monto real.
        Assert.Equal(4999, onboarding.GrossAmountCents);
        Assert.Equal(0, onboarding.TotalDiscountCents);
        Assert.Equal(4999, onboarding.NetAmountCents);
        Assert.Equal("USD", onboarding.Currency);
    }

    [Fact]
    public void RecordSettledAmount_is_noop_for_the_zero_amount_carril()
    {
        var onboarding = AtPaymentCompleted();

        onboarding.RecordSettledAmount(0, "USD");

        Assert.Null(onboarding.NetAmountCents);
    }

    // ---------- MarkPaymentFailed ----------

    [Fact]
    public void MarkPaymentFailed_transitions_from_payment_processing()
    {
        var onboarding = AtPaymentProcessing();

        var result = onboarding.MarkPaymentFailed("card_declined");

        Assert.True(result.IsSuccess);
        Assert.Equal(TenantOnboardingStatus.PaymentFailed, onboarding.Status);
        Assert.Equal("card_declined", onboarding.FailureReason);
    }

    [Fact]
    public void MarkPaymentFailed_rejects_wrong_state()
    {
        var onboarding = Valid();

        var result = onboarding.MarkPaymentFailed("card_declined");

        Assert.True(result.IsFailure);
        Assert.Equal("Onboarding.InvalidState", result.Error.Code);
    }

    // ---------- SetRegistrationToken ----------

    [Fact]
    public void SetRegistrationToken_transitions_from_payment_completed()
    {
        var onboarding = AtPaymentCompleted();
        var hash = ValidHash();
        var expires = Now.AddHours(72);

        var result = onboarding.SetRegistrationToken(hash, expires);

        Assert.True(result.IsSuccess);
        Assert.Equal(TenantOnboardingStatus.RegistrationPending, onboarding.Status);
        Assert.Equal(hash.Value, onboarding.RegistrationTokenHash);
        Assert.Equal(expires, onboarding.RegistrationTokenExpiresAtUtc);
    }

    [Fact]
    public void SetRegistrationToken_rejects_wrong_state()
    {
        var onboarding = Valid();

        var result = onboarding.SetRegistrationToken(ValidHash(), Now.AddHours(72));

        Assert.True(result.IsFailure);
        Assert.Equal("Onboarding.InvalidState", result.Error.Code);
    }

    // ---------- StartProvisioning ----------

    [Fact]
    public void StartProvisioning_transitions_from_registration_pending()
    {
        var onboarding = AtRegistrationPending();

        var result = onboarding.StartProvisioning(
            "Castillo Tax Services",
            "castillotax",
            Guid.NewGuid(),
            new string('b', 64),
            "203.0.113.10",
            "Mozilla/5.0",
            Now
        );

        Assert.True(result.IsSuccess);
        Assert.Equal(TenantOnboardingStatus.Provisioning, onboarding.Status);
        Assert.Equal(TenantProvisioningStep.Tenant, onboarding.CurrentStep);
        Assert.Equal("castillotax", onboarding.RequestedSubdomain);
        Assert.Null(onboarding.TimeZoneId);
    }

    [Theory]
    [InlineData("America/Chicago", "America/Chicago")]
    [InlineData(" America/New_York ", "America/New_York")]
    [InlineData("Not/AZone", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void StartProvisioning_keeps_only_a_valid_browser_time_zone_and_never_fails(
        string? timeZoneId,
        string? expected
    )
    {
        var onboarding = AtRegistrationPending();

        var result = onboarding.StartProvisioning(
            "Castillo Tax Services",
            "castillotax",
            Guid.NewGuid(),
            new string('b', 64),
            "203.0.113.10",
            "Mozilla/5.0",
            Now,
            timeZoneId
        );

        Assert.True(result.IsSuccess);
        Assert.Equal(expected, onboarding.TimeZoneId);
    }

    [Fact]
    public void StartProvisioning_rejects_wrong_state()
    {
        var onboarding = Valid();

        var result = onboarding.StartProvisioning(
            "Castillo Tax Services",
            "castillotax",
            Guid.NewGuid(),
            new string('b', 64),
            "203.0.113.10",
            "Mozilla/5.0",
            Now
        );

        Assert.True(result.IsFailure);
        Assert.Equal("Onboarding.InvalidState", result.Error.Code);
    }

    [Fact]
    public void StartProvisioning_rejects_used_token()
    {
        var onboarding = AtRegistrationPending();
        onboarding.ConsumeRegistrationToken(Now);

        var result = onboarding.StartProvisioning(
            "Castillo Tax Services",
            "castillotax",
            Guid.NewGuid(),
            new string('b', 64),
            "203.0.113.10",
            "Mozilla/5.0",
            Now
        );

        Assert.True(result.IsFailure);
        Assert.Equal("Onboarding.TokenUsed", result.Error.Code);
    }

    [Fact]
    public void StartProvisioning_rejects_expired_token()
    {
        var onboarding = AtRegistrationPending();

        var result = onboarding.StartProvisioning(
            "Castillo Tax Services",
            "castillotax",
            Guid.NewGuid(),
            new string('b', 64),
            "203.0.113.10",
            "Mozilla/5.0",
            Now.AddHours(73)
        );

        Assert.True(result.IsFailure);
        Assert.Equal("Onboarding.TokenExpired", result.Error.Code);
    }

    [Fact]
    public void StartProvisioning_rejects_missing_office_name()
    {
        var onboarding = AtRegistrationPending();

        var result = onboarding.StartProvisioning(
            "",
            "castillotax",
            Guid.NewGuid(),
            new string('b', 64),
            "203.0.113.10",
            "Mozilla/5.0",
            Now
        );

        Assert.True(result.IsFailure);
        Assert.Equal("Onboarding.RegistrationDetails", result.Error.Code);
    }

    // ---------- SetTenantCreated ----------

    [Fact]
    public void SetTenantCreated_advances_to_tenant_admin_step()
    {
        var onboarding = AtProvisioning();
        var tenantId = Guid.NewGuid();

        var result = onboarding.SetTenantCreated(tenantId);

        Assert.True(result.IsSuccess);
        Assert.Equal(tenantId, onboarding.TenantId);
        Assert.Equal(TenantProvisioningStep.TenantAdmin, onboarding.CurrentStep);
    }

    [Fact]
    public void SetTenantCreated_is_idempotent_for_the_same_tenant_id()
    {
        var onboarding = AtProvisioning();
        var tenantId = Guid.NewGuid();
        onboarding.SetTenantCreated(tenantId);

        var result = onboarding.SetTenantCreated(tenantId);

        Assert.True(result.IsSuccess);
        Assert.Equal(TenantProvisioningStep.TenantAdmin, onboarding.CurrentStep);
    }

    [Fact]
    public void SetTenantCreated_rejects_wrong_step()
    {
        var onboarding = AtProvisioningAtStep(TenantProvisioningStep.Subscription, out _);

        var result = onboarding.SetTenantCreated(Guid.NewGuid());

        Assert.True(result.IsFailure);
        Assert.Equal("Onboarding.InvalidState", result.Error.Code);
    }

    // ---------- SetTenantAdminCreated ----------

    [Fact]
    public void SetTenantAdminCreated_advances_to_subscription_step()
    {
        var onboarding = AtProvisioningAtStep(TenantProvisioningStep.TenantAdmin, out _);
        var userId = Guid.NewGuid();

        var result = onboarding.SetTenantAdminCreated(userId);

        Assert.True(result.IsSuccess);
        Assert.Equal(userId, onboarding.UserId);
        Assert.Equal(TenantProvisioningStep.Subscription, onboarding.CurrentStep);
    }

    [Fact]
    public void SetTenantAdminCreated_rejects_wrong_step()
    {
        var onboarding = AtProvisioning();

        var result = onboarding.SetTenantAdminCreated(Guid.NewGuid());

        Assert.True(result.IsFailure);
        Assert.Equal("Onboarding.InvalidState", result.Error.Code);
    }

    // ---------- SetSubscriptionActivated ----------

    [Fact]
    public void SetSubscriptionActivated_advances_to_cloud_storage_step()
    {
        var onboarding = AtProvisioningAtStep(TenantProvisioningStep.Subscription, out _);
        var subscriptionId = Guid.NewGuid();

        var result = onboarding.SetSubscriptionActivated(subscriptionId);

        Assert.True(result.IsSuccess);
        Assert.Equal(subscriptionId, onboarding.SubscriptionId);
        Assert.Equal(TenantProvisioningStep.CloudStorage, onboarding.CurrentStep);
    }

    [Fact]
    public void SetSubscriptionActivated_rejects_wrong_step()
    {
        var onboarding = AtProvisioning();

        var result = onboarding.SetSubscriptionActivated(Guid.NewGuid());

        Assert.True(result.IsFailure);
        Assert.Equal("Onboarding.InvalidState", result.Error.Code);
    }

    // ---------- MarkStepCompleted ----------

    [Fact]
    public void MarkStepCompleted_progresses_cloud_storage_subdomain_and_defaults()
    {
        var onboarding = AtProvisioningAtStep(TenantProvisioningStep.CloudStorage, out _);

        Assert.True(onboarding.MarkStepCompleted(TenantProvisioningStep.CloudStorage).IsSuccess);
        Assert.Equal(TenantProvisioningStep.Subdomain, onboarding.CurrentStep);

        Assert.True(onboarding.MarkStepCompleted(TenantProvisioningStep.Subdomain).IsSuccess);
        Assert.Equal(TenantProvisioningStep.Defaults, onboarding.CurrentStep);

        Assert.True(onboarding.MarkStepCompleted(TenantProvisioningStep.Defaults).IsSuccess);
        Assert.Equal(TenantProvisioningStep.Completed, onboarding.CurrentStep);
    }

    [Fact]
    public void MarkStepCompleted_is_idempotent_on_replay()
    {
        var onboarding = AtProvisioningAtStep(TenantProvisioningStep.CloudStorage, out _);
        onboarding.MarkStepCompleted(TenantProvisioningStep.CloudStorage);

        var result = onboarding.MarkStepCompleted(TenantProvisioningStep.CloudStorage);

        Assert.True(result.IsSuccess);
        Assert.Equal(TenantProvisioningStep.Subdomain, onboarding.CurrentStep);
    }

    [Fact]
    public void MarkStepCompleted_rejects_step_out_of_order()
    {
        var onboarding = AtProvisioning();

        var result = onboarding.MarkStepCompleted(TenantProvisioningStep.Subdomain);

        Assert.True(result.IsFailure);
        Assert.Equal("Onboarding.InvalidState", result.Error.Code);
    }

    [Fact]
    public void MarkStepCompleted_rejects_none_and_completed()
    {
        var onboarding = AtProvisioning();

        Assert.Equal("Onboarding.InvalidStep", onboarding.MarkStepCompleted(TenantProvisioningStep.None).Error.Code);
        Assert.Equal(
            "Onboarding.InvalidStep",
            onboarding.MarkStepCompleted(TenantProvisioningStep.Completed).Error.Code
        );
    }

    // ---------- MarkProvisioningFailed / ResumeProvisioning / MarkManualReview ----------

    [Fact]
    public void MarkProvisioningFailed_records_failed_step_and_reason()
    {
        var onboarding = AtProvisioningAtStep(TenantProvisioningStep.Subscription, out _);

        var result = onboarding.MarkProvisioningFailed(
            TenantProvisioningStep.Subscription,
            "Subscription.DbUnavailable",
            "SQL timeout while activating the subscription."
        );

        Assert.True(result.IsSuccess);
        Assert.Equal(TenantOnboardingStatus.ProvisioningFailed, onboarding.Status);
        Assert.Equal(TenantProvisioningStep.Subscription, onboarding.FailedStep);
        Assert.Equal("Subscription.DbUnavailable", onboarding.FailureCode);
    }

    [Fact]
    public void MarkProvisioningFailed_rejects_wrong_state()
    {
        var onboarding = Valid();

        var result = onboarding.MarkProvisioningFailed(TenantProvisioningStep.Tenant, "Tenant.DbUnavailable", "x");

        Assert.True(result.IsFailure);
        Assert.Equal("Onboarding.InvalidState", result.Error.Code);
    }

    [Fact]
    public void ResumeProvisioning_returns_to_provisioning_from_failed()
    {
        var onboarding = AtProvisioning();
        onboarding.MarkProvisioningFailed(TenantProvisioningStep.Tenant, "Tenant.DbUnavailable", "timeout");

        var result = onboarding.ResumeProvisioning(Now);

        Assert.True(result.IsSuccess);
        Assert.Equal(TenantOnboardingStatus.Provisioning, onboarding.Status);
    }

    [Fact]
    public void ResumeProvisioning_rejects_wrong_state()
    {
        var onboarding = AtProvisioning();

        var result = onboarding.ResumeProvisioning(Now);

        Assert.True(result.IsFailure);
        Assert.Equal("Onboarding.InvalidState", result.Error.Code);
    }

    [Fact]
    public void MarkManualReview_transitions_from_provisioning_failed()
    {
        var onboarding = AtProvisioning();
        onboarding.MarkProvisioningFailed(TenantProvisioningStep.Tenant, "Tenant.DbUnavailable", "timeout");

        var result = onboarding.MarkManualReview("Retries exhausted after 24h.");

        Assert.True(result.IsSuccess);
        Assert.Equal(TenantOnboardingStatus.ManualReview, onboarding.Status);
    }

    [Fact]
    public void MarkManualReview_rejects_wrong_state()
    {
        var onboarding = AtProvisioning();

        var result = onboarding.MarkManualReview("Retries exhausted after 24h.");

        Assert.True(result.IsFailure);
        Assert.Equal("Onboarding.InvalidState", result.Error.Code);
    }

    // ---------- MarkCompleted / ConsumeRegistrationToken ----------

    [Fact]
    public void MarkCompleted_transitions_once_all_steps_are_done()
    {
        var onboarding = AtReadyToComplete();

        var result = onboarding.MarkCompleted(Now);

        Assert.True(result.IsSuccess);
        Assert.Equal(TenantOnboardingStatus.Completed, onboarding.Status);
        Assert.Equal(Now, onboarding.RegistrationCompletedAtUtc);
    }

    [Fact]
    public void MarkCompleted_is_idempotent_when_already_completed()
    {
        var onboarding = AtReadyToComplete();
        onboarding.MarkCompleted(Now);

        var result = onboarding.MarkCompleted(Now.AddSeconds(1));

        Assert.True(result.IsSuccess);
        Assert.Equal(TenantOnboardingStatus.Completed, onboarding.Status);
    }

    [Fact]
    public void MarkCompleted_rejects_when_steps_are_not_all_done()
    {
        var onboarding = AtProvisioning();

        var result = onboarding.MarkCompleted(Now);

        Assert.True(result.IsFailure);
        Assert.Equal("Onboarding.InvalidState", result.Error.Code);
    }

    [Fact]
    public void ConsumeRegistrationToken_marks_token_as_used()
    {
        var onboarding = AtRegistrationPending();

        var result = onboarding.ConsumeRegistrationToken(Now);

        Assert.True(result.IsSuccess);
        Assert.Equal(Now, onboarding.RegistrationTokenUsedAtUtc);
    }

    [Fact]
    public void ConsumeRegistrationToken_is_idempotent_on_replay()
    {
        var onboarding = AtRegistrationPending();
        onboarding.ConsumeRegistrationToken(Now);

        var result = onboarding.ConsumeRegistrationToken(Now.AddSeconds(1));

        Assert.True(result.IsSuccess);
        Assert.Equal(Now, onboarding.RegistrationTokenUsedAtUtc);
    }

    [Fact]
    public void ConsumeRegistrationToken_rejects_when_no_token_was_issued()
    {
        var onboarding = Valid();

        var result = onboarding.ConsumeRegistrationToken(Now);

        Assert.True(result.IsFailure);
        Assert.Equal("Onboarding.NoToken", result.Error.Code);
    }

    // ---------- Cancel / MarkExpired / MarkRefunded ----------

    [Theory]
    [MemberData(nameof(CancellableStates))]
    public void Cancel_succeeds_from_cancellable_states(TenantOnboarding onboarding)
    {
        var result = onboarding.Cancel("Customer requested cancellation.");

        Assert.True(result.IsSuccess);
        Assert.Equal(TenantOnboardingStatus.Cancelled, onboarding.Status);
    }

    public static IEnumerable<object[]> CancellableStates()
    {
        yield return new object[] { Valid() };
        yield return new object[] { AtPaymentProcessing() };
        yield return new object[] { PaymentFailedOnboarding() };
    }

    private static TenantOnboarding PaymentFailedOnboarding()
    {
        var onboarding = AtPaymentProcessing();
        onboarding.MarkPaymentFailed("card_declined");
        return onboarding;
    }

    [Fact]
    public void Cancel_rejects_states_past_payment()
    {
        var onboarding = AtPaymentCompleted();

        var result = onboarding.Cancel("too late");

        Assert.True(result.IsFailure);
        Assert.Equal("Onboarding.InvalidState", result.Error.Code);
    }

    [Theory]
    [MemberData(nameof(ExpirableStates))]
    public void MarkExpired_succeeds_from_expirable_states(TenantOnboarding onboarding)
    {
        var result = onboarding.MarkExpired();

        Assert.True(result.IsSuccess);
        Assert.Equal(TenantOnboardingStatus.Expired, onboarding.Status);
    }

    public static IEnumerable<object[]> ExpirableStates()
    {
        yield return new object[] { Valid() };
        yield return new object[] { AtPaymentProcessing() };
        yield return new object[] { AtRegistrationPending() };
    }

    [Fact]
    public void MarkExpired_rejects_states_past_registration()
    {
        var onboarding = AtProvisioning();

        var result = onboarding.MarkExpired();

        Assert.True(result.IsFailure);
        Assert.Equal("Onboarding.InvalidState", result.Error.Code);
    }

    [Fact]
    public void MarkRefunded_succeeds_from_provisioning_failed()
    {
        var onboarding = AtProvisioning();
        onboarding.MarkProvisioningFailed(TenantProvisioningStep.Tenant, "Tenant.DbUnavailable", "timeout");

        var result = onboarding.MarkRefunded("Cannot recover, refunding per support decision.");

        Assert.True(result.IsSuccess);
        Assert.Equal(TenantOnboardingStatus.Refunded, onboarding.Status);
    }

    [Fact]
    public void MarkRefunded_succeeds_from_manual_review()
    {
        var onboarding = AtProvisioning();
        onboarding.MarkProvisioningFailed(TenantProvisioningStep.Tenant, "Tenant.DbUnavailable", "timeout");
        onboarding.MarkManualReview("escalated");

        var result = onboarding.MarkRefunded("Cannot recover, refunding per support decision.");

        Assert.True(result.IsSuccess);
        Assert.Equal(TenantOnboardingStatus.Refunded, onboarding.Status);
    }

    [Fact]
    public void MarkRefunded_rejects_wrong_state()
    {
        var onboarding = Valid();

        var result = onboarding.MarkRefunded("too early");

        Assert.True(result.IsFailure);
        Assert.Equal("Onboarding.InvalidState", result.Error.Code);
    }

    // Cobrado, nunca registró la oficina y el plazo venció: el dinero se puede devolver.
    [Fact]
    public void MarkRefunded_succeeds_from_expired_with_a_settled_payment()
    {
        var onboarding = Valid();
        onboarding.MarkPaymentProcessing(Guid.NewGuid(), "pi_expired");
        onboarding.MarkPaymentCompleted("pi_expired", Now);
        onboarding.SetRegistrationToken(RegistrationTokenHash.Create(new string('a', 64)).Value, Now.AddHours(72));
        onboarding.MarkExpired();

        Assert.True(onboarding.CanBeRefunded);
        Assert.True(onboarding.MarkRefunded("Customer never finished.").IsSuccess);
        Assert.Equal(TenantOnboardingStatus.Refunded, onboarding.Status);
        Assert.False(onboarding.CanBeRefunded);
    }

    [Fact]
    public void MarkRefunded_rejects_an_expired_sign_up_that_never_paid()
    {
        var onboarding = Valid();
        onboarding.MarkExpired();

        Assert.False(onboarding.CanBeRefunded);
        Assert.Equal("Onboarding.InvalidState", onboarding.MarkRefunded("nothing to refund").Error.Code);
    }

    // ---------- MarkProvisioningStalled ----------

    [Fact]
    public void MarkProvisioningStalled_records_the_current_step_as_failed()
    {
        var onboarding = AtProvisioning();

        var result = onboarding.MarkProvisioningStalled(Now + TenantOnboarding.ProvisioningStalledAfter);

        Assert.True(result.IsSuccess);
        Assert.Equal(TenantOnboardingStatus.ProvisioningFailed, onboarding.Status);
        Assert.Equal(TenantProvisioningStep.Tenant, onboarding.FailedStep);
        Assert.Equal(TenantOnboarding.ProvisioningStalledCode, onboarding.FailureCode);
        Assert.True(onboarding.CanResumeProvisioning);
    }

    [Fact]
    public void MarkProvisioningStalled_waits_for_a_setup_that_is_still_on_time()
    {
        var onboarding = AtProvisioning();

        var result = onboarding.MarkProvisioningStalled(
            Now + TenantOnboarding.ProvisioningStalledAfter - TimeSpan.FromSeconds(1)
        );

        Assert.Equal("Onboarding.InvalidState", result.Error.Code);
        Assert.Equal(TenantOnboardingStatus.Provisioning, onboarding.Status);
    }

    [Fact]
    public void ResumeProvisioning_restarts_the_stalled_clock()
    {
        var onboarding = AtProvisioning();
        var stalledAt = Now + TenantOnboarding.ProvisioningStalledAfter;
        onboarding.MarkProvisioningStalled(stalledAt);

        Assert.True(onboarding.ResumeProvisioning(stalledAt).IsSuccess);

        Assert.Equal(stalledAt, onboarding.ProvisioningStartedAtUtc);
        Assert.True(onboarding.MarkProvisioningStalled(stalledAt.AddMinutes(1)).IsFailure);
    }

    // ---------- ScheduleRetry / ResetRetryState (Fase 17) ----------

    [Fact]
    public void ScheduleRetry_sets_next_retry_without_consuming_attempt()
    {
        var onboarding = AtProvisioning();
        onboarding.MarkProvisioningFailed(TenantProvisioningStep.Tenant, "Tenant.RequestFailed", "network blip");

        var result = onboarding.ScheduleRetry(Now.AddMinutes(5));

        Assert.True(result.IsSuccess);
        Assert.Equal(0, onboarding.RetryAttempt);
        Assert.Equal(Now.AddMinutes(5), onboarding.NextRetryAtUtc);
    }

    [Fact]
    public void ScheduleRetry_preserves_dispatched_attempts_across_repeated_failures()
    {
        var onboarding = AtProvisioning();
        onboarding.MarkProvisioningFailed(TenantProvisioningStep.Tenant, "Tenant.RequestFailed", "network blip");
        onboarding.ScheduleRetry(Now.AddMinutes(5));
        onboarding.MarkRetryDispatched(Now.AddMinutes(10));
        onboarding.ResumeProvisioning(Now);
        onboarding.MarkProvisioningFailed(TenantProvisioningStep.Tenant, "Tenant.RequestFailed", "network blip again");

        var result = onboarding.ScheduleRetry(Now.AddMinutes(15));

        Assert.True(result.IsSuccess);
        Assert.Equal(1, onboarding.RetryAttempt);
    }

    [Fact]
    public void ScheduleRetry_rejects_wrong_state()
    {
        var onboarding = AtProvisioning();

        var result = onboarding.ScheduleRetry(Now.AddMinutes(5));

        Assert.True(result.IsFailure);
        Assert.Equal("Onboarding.InvalidState", result.Error.Code);
    }

    [Fact]
    public void MarkRetryDispatched_preserves_failure_context_and_consumes_attempt()
    {
        var onboarding = AtProvisioning();
        onboarding.MarkProvisioningFailed(TenantProvisioningStep.Tenant, "Tenant.RequestFailed", "network blip");
        onboarding.ScheduleRetry(Now.AddMinutes(-1));

        var result = onboarding.MarkRetryDispatched(Now.AddMinutes(5));

        Assert.True(result.IsSuccess);
        Assert.Equal(TenantOnboardingStatus.ProvisioningFailed, onboarding.Status);
        Assert.Equal(TenantProvisioningStep.Tenant, onboarding.FailedStep);
        Assert.Equal("Tenant.RequestFailed", onboarding.FailureCode);
        Assert.Equal(1, onboarding.RetryAttempt);
        Assert.Equal(Now.AddMinutes(5), onboarding.NextRetryAtUtc);
    }

    [Fact]
    public void MarkRetryDispatched_rejects_wrong_state()
    {
        var onboarding = AtProvisioning();

        var result = onboarding.MarkRetryDispatched(Now.AddMinutes(5));

        Assert.True(result.IsFailure);
        Assert.Equal("Onboarding.InvalidState", result.Error.Code);
    }

    [Fact]
    public void ResumeProvisioning_does_not_reset_retry_attempt()
    {
        var onboarding = AtProvisioning();
        onboarding.MarkProvisioningFailed(TenantProvisioningStep.Tenant, "Tenant.RequestFailed", "network blip");
        onboarding.ScheduleRetry(Now.AddMinutes(5));
        onboarding.MarkRetryDispatched(Now.AddMinutes(10));

        onboarding.ResumeProvisioning(Now);

        Assert.Equal(1, onboarding.RetryAttempt);
    }

    [Fact]
    public void ResetRetryState_clears_attempt_and_next_retry()
    {
        var onboarding = AtProvisioning();
        onboarding.MarkProvisioningFailed(TenantProvisioningStep.Tenant, "Tenant.RequestFailed", "network blip");
        onboarding.ScheduleRetry(Now.AddMinutes(5));
        onboarding.MarkRetryDispatched(Now.AddMinutes(10));

        var result = onboarding.ResetRetryState();

        Assert.True(result.IsSuccess);
        Assert.Equal(0, onboarding.RetryAttempt);
        Assert.Null(onboarding.NextRetryAtUtc);
    }

    [Fact]
    public void ResetRetryState_rejects_wrong_state()
    {
        var onboarding = AtProvisioning();

        var result = onboarding.ResetRetryState();

        Assert.True(result.IsFailure);
        Assert.Equal("Onboarding.InvalidState", result.Error.Code);
    }

    // ---------- UpdateProvisioningInputs (Fase 17) ----------

    [Fact]
    public void UpdateProvisioningInputs_updates_subdomain_and_plan()
    {
        var onboarding = AtProvisioning();
        onboarding.MarkProvisioningFailed(TenantProvisioningStep.Tenant, "Tenant.SubdomainTaken", "taken");
        var newPlanId = Guid.NewGuid();

        var result = onboarding.UpdateProvisioningInputs("newsubdomain", newPlanId);

        Assert.True(result.IsSuccess);
        Assert.Equal("newsubdomain", onboarding.RequestedSubdomain);
        Assert.Equal(newPlanId, onboarding.PlanId);
    }

    [Fact]
    public void UpdateProvisioningInputs_allows_partial_update()
    {
        var onboarding = AtProvisioning();
        var originalPlanId = onboarding.PlanId;
        onboarding.MarkProvisioningFailed(TenantProvisioningStep.Tenant, "Tenant.SubdomainTaken", "taken");

        var result = onboarding.UpdateProvisioningInputs("newsubdomain", null);

        Assert.True(result.IsSuccess);
        Assert.Equal("newsubdomain", onboarding.RequestedSubdomain);
        Assert.Equal(originalPlanId, onboarding.PlanId);
    }

    [Fact]
    public void UpdateProvisioningInputs_rejects_blank_subdomain()
    {
        var onboarding = AtProvisioning();
        onboarding.MarkProvisioningFailed(TenantProvisioningStep.Tenant, "Tenant.SubdomainTaken", "taken");

        var result = onboarding.UpdateProvisioningInputs("   ", null);

        Assert.True(result.IsFailure);
        Assert.Equal("Onboarding.RegistrationDetails", result.Error.Code);
    }

    [Fact]
    public void UpdateProvisioningInputs_rejects_empty_plan()
    {
        var onboarding = AtProvisioning();
        onboarding.MarkProvisioningFailed(TenantProvisioningStep.Tenant, "Tenant.SubdomainTaken", "taken");

        var result = onboarding.UpdateProvisioningInputs(null, Guid.Empty);

        Assert.True(result.IsFailure);
        Assert.Equal("Onboarding.Plan", result.Error.Code);
    }

    [Fact]
    public void UpdateProvisioningInputs_rejects_wrong_state()
    {
        var onboarding = AtProvisioning();

        var result = onboarding.UpdateProvisioningInputs("newsubdomain", null);

        Assert.True(result.IsFailure);
        Assert.Equal("Onboarding.InvalidState", result.Error.Code);
    }

    // ---------- AdminForceComplete (Fase 17) ----------

    [Fact]
    public void AdminForceComplete_completes_when_all_identities_exist()
    {
        var onboarding = AtProvisioningAtStep(TenantProvisioningStep.CloudStorage, out _);
        onboarding.MarkProvisioningFailed(TenantProvisioningStep.CloudStorage, "CloudStorage.RequestFailed", "timeout");

        var result = onboarding.AdminForceComplete("Manually verified all downstream resources exist.", Now);

        Assert.True(result.IsSuccess);
        Assert.Equal(TenantOnboardingStatus.Completed, onboarding.Status);
        Assert.Equal(TenantProvisioningStep.Completed, onboarding.CurrentStep);
        Assert.Equal(Now, onboarding.RegistrationCompletedAtUtc);
    }

    [Fact]
    public void AdminForceComplete_rejects_when_tenant_admin_or_subscription_missing()
    {
        var onboarding = AtProvisioningAtStep(TenantProvisioningStep.TenantAdmin, out _);
        onboarding.MarkProvisioningFailed(TenantProvisioningStep.TenantAdmin, "Auth.RequestFailed", "timeout");

        var result = onboarding.AdminForceComplete("Trying to skip ahead.", Now);

        Assert.True(result.IsFailure);
        Assert.Equal("Onboarding.ForceCompleteIncomplete", result.Error.Code);
    }

    [Fact]
    public void AdminForceComplete_rejects_wrong_state()
    {
        var onboarding = AtProvisioning();

        var result = onboarding.AdminForceComplete("too early", Now);

        Assert.True(result.IsFailure);
        Assert.Equal("Onboarding.InvalidState", result.Error.Code);
    }

    // ---------- Full happy path ----------

    [Fact]
    public void Full_happy_path_reaches_completed_with_all_ids_set()
    {
        var onboarding = Valid();
        var paymentId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var subscriptionId = Guid.NewGuid();

        Assert.True(onboarding.MarkPaymentProcessing(paymentId, "cs_test_full").IsSuccess);
        Assert.True(onboarding.MarkPaymentCompleted("cs_test_full", Now).IsSuccess);
        Assert.True(onboarding.SetRegistrationToken(ValidHash(), Now.AddHours(72)).IsSuccess);
        Assert.True(
            onboarding
                .StartProvisioning(
                    "Castillo Tax Services",
                    "castillotax",
                    Guid.NewGuid(),
                    new string('b', 64),
                    "203.0.113.10",
                    "Mozilla/5.0",
                    Now
                )
                .IsSuccess
        );
        Assert.True(onboarding.SetTenantCreated(tenantId).IsSuccess);
        Assert.True(onboarding.SetTenantAdminCreated(userId).IsSuccess);
        Assert.True(onboarding.SetSubscriptionActivated(subscriptionId).IsSuccess);
        Assert.True(onboarding.MarkStepCompleted(TenantProvisioningStep.CloudStorage).IsSuccess);
        Assert.True(onboarding.MarkStepCompleted(TenantProvisioningStep.Subdomain).IsSuccess);
        Assert.True(onboarding.MarkStepCompleted(TenantProvisioningStep.Defaults).IsSuccess);
        Assert.True(onboarding.MarkCompleted(Now).IsSuccess);
        Assert.True(onboarding.ConsumeRegistrationToken(Now).IsSuccess);

        Assert.Equal(TenantOnboardingStatus.Completed, onboarding.Status);
        Assert.Equal(TenantProvisioningStep.Completed, onboarding.CurrentStep);
        Assert.Equal(tenantId, onboarding.TenantId);
        Assert.Equal(userId, onboarding.UserId);
        Assert.Equal(subscriptionId, onboarding.SubscriptionId);
        Assert.NotNull(onboarding.RegistrationTokenUsedAtUtc);
        Assert.NotNull(onboarding.RegistrationCompletedAtUtc);
    }
}
