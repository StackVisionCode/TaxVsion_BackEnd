using BuildingBlocks.Common;
using BuildingBlocks.Messaging.AuthIntegrationEvents;
using BuildingBlocks.Results;
using Microsoft.Extensions.Options;
using TaxVision.Notification.Application.Abstractions;
using TaxVision.Notification.Application.Common;
using TaxVision.Notification.Application.Consumers;
using TaxVision.Notification.Domain.Notifications;
using TaxVision.Notification.Tests.TestDoubles;

namespace TaxVision.Notification.Tests;

/// <summary>
/// El aviso del ciclo de vida de la suscripción elige plantilla por estado y, para la cancelación programada,
/// por motivo: cancelar al fin del período deja la suscripción Active, así que el estado solo no alcanza.
/// </summary>
public sealed class SubscriptionLifecycleEmailConsumerTests
{
    private static readonly PortalOptions Portal = new();

    [Fact]
    public async Task A_scheduled_cancellation_sends_its_own_template_with_the_end_date()
    {
        var gateway = new RecordingEmailDispatchGateway();
        var scribe = new CapturingScribeRenderClient();
        var evt = Event(
            "Active",
            "CancellationScheduled",
            accessEndsAtUtc: new DateTime(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc)
        );

        await HandleAsync(evt, gateway, scribe);

        var queued = Assert.Single(gateway.Queued);
        Assert.Equal("subscription.cancellation_scheduled", queued.TemplateKey);
        Assert.Equal("owner@acme.test", queued.To);
        Assert.Equal(evt.EventId, queued.RelatedEventId);
        Assert.Equal("subscription.cancellation_scheduled.v1", scribe.LastEventKey);
        // Fase 5: la fecha viaja tipada; Scribe la imprime en la zona de la oficina.
        Assert.Equal("2026-10-01T00:00:00.0000000Z", Instant(scribe.LastVariables!["access_ends_date"]));
    }

    // El recordatorio lo publica un job: cada pasada trae un EventId nuevo, así que la deduplicación por
    // evento no protege. La clave estable es lo único que evita mandarlo dos veces el mismo día.
    [Fact]
    public async Task The_access_ending_reminder_carries_a_stable_idempotency_key()
    {
        var gateway = new RecordingEmailDispatchGateway();
        var scribe = new CapturingScribeRenderClient();
        var accessEndsAtUtc = new DateTime(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc);
        var evt = Event("Active", "AccessEnding", accessEndsAtUtc);

        await HandleAsync(evt, gateway, scribe);
        await HandleAsync(evt with { }, gateway, scribe);

        Assert.Equal(2, gateway.Queued.Count);
        Assert.Equal("subscription.access_ending", gateway.Queued[0].TemplateKey);
        Assert.Equal($"{evt.TenantId:N}:access-ending:20261001", gateway.Queued[0].IdempotencyKey);
        // Dos pasadas del job, la MISMA clave: el guard de Postmaster manda uno solo.
        Assert.Equal(gateway.Queued[0].IdempotencyKey, gateway.Queued[1].IdempotencyKey);
    }

    /// <summary>TZ-E07: el aviso de 7 días y el de 1 día tienen la misma fecha de fin; con la misma clave el segundo no salía.</summary>
    [Fact]
    public async Task The_seven_day_and_one_day_access_ending_notices_do_not_share_a_key()
    {
        var gateway = new RecordingEmailDispatchGateway();
        var scribe = new CapturingScribeRenderClient();
        var evt = Event("Active", "AccessEnding", new DateTime(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc));

        await HandleAsync(evt with { NoticeDaysBefore = 7 }, gateway, scribe);
        await HandleAsync(evt with { NoticeDaysBefore = 1 }, gateway, scribe);

        Assert.Equal($"{evt.TenantId:N}:access-ending:20261001:7d", gateway.Queued[0].IdempotencyKey);
        Assert.Equal($"{evt.TenantId:N}:access-ending:20261001:1d", gateway.Queued[1].IdempotencyKey);
    }

    // Los otros avisos se deduplican por evento, así que no llevan clave propia.
    [Fact]
    public async Task Other_subscription_emails_keep_deduplicating_by_event()
    {
        var gateway = new RecordingEmailDispatchGateway();

        await HandleAsync(Event("Expired", "CancellationEnded"), gateway, new CapturingScribeRenderClient());

        Assert.Null(Assert.Single(gateway.Queued).IdempotencyKey);
    }

    // Sin ese motivo, Active sigue significando "reactivada": la cancelación no puede robarse esa plantilla.
    [Fact]
    public async Task An_active_subscription_recovered_still_sends_the_reactivated_template()
    {
        var gateway = new RecordingEmailDispatchGateway();
        var scribe = new CapturingScribeRenderClient();

        await HandleAsync(Event("Active", "PaymentRecovered"), gateway, scribe);

        Assert.Equal("subscription.reactivated", Assert.Single(gateway.Queued).TemplateKey);
    }

    [Fact]
    public async Task An_unknown_status_sends_nothing()
    {
        var gateway = new RecordingEmailDispatchGateway();

        await HandleAsync(Event("Draft", "Unknown"), gateway, new CapturingScribeRenderClient());

        Assert.Empty(gateway.Queued);
    }

    // ---------- Cobro automático de renovación fallido: un correo por intento ----------

    [Fact]
    public async Task A_failed_charge_attempt_sends_the_failed_charge_template_with_the_retry_date()
    {
        var gateway = new RecordingEmailDispatchGateway();
        var scribe = new CapturingScribeRenderClient();
        var evt = ChargeFailed(attempt: 2, isFinal: false);

        await HandleAsync(evt, gateway, scribe);

        var queued = Assert.Single(gateway.Queued);
        Assert.Equal("subscription.recurring_charge_failed", queued.TemplateKey);
        Assert.Equal("subscription.recurring_charge_failed.v1", scribe.LastEventKey);
        var vars = scribe.LastVariables!;
        Assert.Equal("Professional plan", vars["item_description"]);
        Assert.Equal("$49.00", vars["amount"]);
        Assert.Equal("Visa", vars["card_brand"]);
        Assert.Equal(true, vars["has_card"]);
        Assert.Equal("2", vars["attempt_number"]);
        Assert.Equal("4", vars["max_attempts"]);
        Assert.Equal(false, vars["is_final"]);
        Assert.Equal("2026-10-23T12:00:00.0000000Z", Instant(vars["next_retry_date"]));
        // Nunca el código crudo del proveedor.
        Assert.Equal("Your bank declined the charge.", vars["friendly_reason"]);
        Assert.Equal("https://www.taxoffix.io/account/plan", vars["manage_url"]);
    }

    // El último intento llega con la suscripción ya suspendida: el correo de cobro fallido lo explica, no
    // el de "suspended".
    [Fact]
    public async Task The_final_attempt_uses_the_failed_charge_template_even_when_suspended()
    {
        var gateway = new RecordingEmailDispatchGateway();
        var scribe = new CapturingScribeRenderClient();

        await HandleAsync(ChargeFailed(attempt: 4, isFinal: true), gateway, scribe);

        Assert.Equal("subscription.recurring_charge_failed", Assert.Single(gateway.Queued).TemplateKey);
        Assert.Equal(true, scribe.LastVariables!["is_final"]);
        Assert.Equal(
            "your subscription has been suspended and your team can no longer sign in",
            scribe.LastVariables["suspension_effect"]
        );
    }

    // Un reenvío del mismo aviso (otro EventId) no repite el correo; el intento siguiente sí sale.
    [Fact]
    public async Task Each_attempt_has_its_own_idempotency_key()
    {
        var gateway = new RecordingEmailDispatchGateway();
        var paymentId = Guid.NewGuid();

        await HandleAsync(ChargeFailed(2, false, paymentId), gateway, new CapturingScribeRenderClient());
        await HandleAsync(ChargeFailed(2, false, paymentId), gateway, new CapturingScribeRenderClient());
        await HandleAsync(ChargeFailed(3, false, paymentId), gateway, new CapturingScribeRenderClient());

        Assert.Equal($"{paymentId:N}:attempt-2:owner@acme.test", gateway.Queued[0].IdempotencyKey);
        Assert.Equal(gateway.Queued[0].IdempotencyKey, gateway.Queued[1].IdempotencyKey);
        Assert.Equal($"{paymentId:N}:attempt-3:owner@acme.test", gateway.Queued[2].IdempotencyKey);
    }

    private static TenantSubscriptionEmailRequestedIntegrationEvent ChargeFailed(
        int attempt,
        bool isFinal,
        Guid? paymentId = null
    ) =>
        Event(isFinal ? "Suspended" : "Active", "RenewalChargeFailed") with
        {
            Email = "Owner@Acme.test",
            SaaSPaymentId = paymentId ?? Guid.NewGuid(),
            AttemptNumber = attempt,
            MaxAttempts = 4,
            IsFinalAttempt = isFinal,
            NextAttemptAtUtc = isFinal ? null : new DateTime(2026, 10, 23, 12, 0, 0, DateTimeKind.Utc),
            ItemDescription = "Professional plan",
            Amount = "$49.00",
            CardBrand = "visa",
            CardLast4 = "4242",
            FailureCode = "card_declined",
            Consequence = isFinal ? "SubscriptionSuspended" : null,
            ManageUrl = "https://www.taxoffix.io/account/plan",
        };

    // D11 del plan único: cambian las condiciones del plan; un correo por migración aunque el evento se repita.
    [Fact]
    public async Task A_scheduled_plan_terms_change_sends_its_template_with_the_date_and_summary_once()
    {
        var gateway = new RecordingEmailDispatchGateway();
        var scribe = new CapturingScribeRenderClient();
        var migrationId = Guid.NewGuid();
        var evt = Event("Active", "VersionChangeScheduled") with
        {
            VersionChangeEffectiveAtUtc = new DateTime(2026, 12, 15, 0, 0, 0, DateTimeKind.Utc),
            VersionChangeSummary = "price $129.00 → $99.00 per month",
            MigrationId = migrationId,
        };

        await HandleAsync(evt, gateway, scribe);
        await HandleAsync(evt with { EventId = Guid.NewGuid() }, gateway, scribe);

        Assert.Equal("subscription.version_change_scheduled", gateway.Queued[0].TemplateKey);
        Assert.Equal("subscription.version_change_scheduled.v1", scribe.LastEventKey);
        Assert.Equal("2026-12-15T00:00:00.0000000Z", Instant(scribe.LastVariables!["change_date"]));
        Assert.Equal("price $129.00 → $99.00 per month", scribe.LastVariables["change_summary"]);
        Assert.Equal($"{evt.TenantId:N}:version-change:{migrationId:N}", gateway.Queued[0].IdempotencyKey);
        Assert.Equal(gateway.Queued[0].IdempotencyKey, gateway.Queued[1].IdempotencyKey);
    }

    // PRC-06: el resumen del cambio de condiciones (precio incluido) llega en el idioma de quien lee.
    [Fact]
    public async Task A_scheduled_plan_terms_change_reads_its_price_and_limits_in_spanish()
    {
        var scribe = new TestDoubles.RecordingScribeRenderClient();
        var evt = Event("Active", "VersionChangeScheduled") with
        {
            VersionChangeEffectiveAtUtc = new DateTime(2026, 12, 15, 0, 0, 0, DateTimeKind.Utc),
            VersionChangeSummary =
                "price $129.00 → $99.00 per month; included users 10 → 3; storage 5 GB → 10 GB; "
                + "pending invitations 5 → 10; adds calendar, sms; removes campaigns",
            MigrationId = Guid.NewGuid(),
        };

        await SubscriptionLifecycleEmailConsumer.Handle(
            evt,
            new NotificationDispatcherHarness(emailGateway: new RecordingEmailDispatchGateway()).Dispatcher,
            scribe,
            Options.Create(Portal),
            new FixedRecipientLocale("es"),
            new FixedOffices(),
            new InMemoryUserEmailDirectoryRepository(),
            new NoOpCorrelationContext(),
            new NoOpSubscriptionEmailMetrics(),
            new FixedOfficeZone("America/New_York"),
            CancellationToken.None
        );

        Assert.Equal(
            "precio de $129.00 a $99.00 por mes; usuarios incluidos de 10 a 3; almacenamiento de 5 GB a 10 GB; "
                + "invitaciones pendientes de 5 a 10; incluye calendar, sms; ya no incluye campaigns",
            Assert.Single(scribe.Renders).Variables["change_summary"]
        );
    }

    [Theory]
    [InlineData("no changes to your price or limits", "sin cambios en tu precio ni en tus límites")]
    [InlineData("price $1,200.00 → $1,500.00 per year", "precio de $1,200.00 a $1,500.00 por año")]
    [InlineData("storage 15 GB → 5 GB", "almacenamiento de 15 GB a 5 GB")]
    [InlineData("something new", "something new")]
    public void The_plan_terms_summary_is_translated_piece_by_piece(string english, string spanish)
    {
        Assert.Equal(spanish, VersionChangeSummaryText.For(english, "es"));
        Assert.Equal(english, VersionChangeSummaryText.For(english, "en"));
    }

    // V2-F6-L17: la extensión del período usa su propia plantilla con la nueva fecha; un reenvío no la repite.
    [Fact]
    public async Task A_period_extension_sends_its_template_once_with_the_new_end_date()
    {
        var gateway = new RecordingEmailDispatchGateway();
        var scribe = new CapturingScribeRenderClient();
        var evt = Event("Active", "PeriodExtended") with
        {
            AccessEndsAtUtc = new DateTime(2027, 1, 15, 0, 0, 0, DateTimeKind.Utc),
        };

        await HandleAsync(evt, gateway, scribe);
        await HandleAsync(evt with { EventId = Guid.NewGuid() }, gateway, scribe);

        Assert.Equal("subscription.period_extended", gateway.Queued[0].TemplateKey);
        Assert.Equal("subscription.period_extended.v1", scribe.LastEventKey);
        Assert.NotNull(scribe.LastVariables!["access_ends_date"]);
        Assert.NotNull(gateway.Queued[0].IdempotencyKey);
        Assert.Equal(gateway.Queued[0].IdempotencyKey, gateway.Queued[1].IdempotencyKey);
    }

    // PW-05: la propuesta de un operador usa su plantilla; un reenvío de la misma propuesta no repite el correo.
    [Fact]
    public async Task An_operator_plan_change_proposal_sends_its_template_once()
    {
        var gateway = new RecordingEmailDispatchGateway();
        var scribe = new CapturingScribeRenderClient();
        var evt = Event("Active", "OperatorPlanChangeProposed") with
        {
            AccessEndsAtUtc = new DateTime(2027, 1, 15, 0, 0, 0, DateTimeKind.Utc),
            ItemDescription = "Pro",
            Amount = "69.00",
        };

        await HandleAsync(evt, gateway, scribe);
        await HandleAsync(evt with { EventId = Guid.NewGuid() }, gateway, scribe);

        Assert.Equal("subscription.operator_plan_change_proposed", gateway.Queued[0].TemplateKey);
        Assert.Equal("subscription.operator_plan_change_proposed.v1", scribe.LastEventKey);
        Assert.Equal("69.00", scribe.LastVariables!["amount"]);
        Assert.NotNull(gateway.Queued[0].IdempotencyKey);
        Assert.Equal(gateway.Queued[0].IdempotencyKey, gateway.Queued[1].IdempotencyKey);
    }

    // Cambio de ciclo: su propia plantilla, y un reenvío del mismo cambio no repite el correo.
    [Fact]
    public async Task A_billing_cycle_change_sends_its_template_once_with_amount_and_dates()
    {
        var gateway = new RecordingEmailDispatchGateway();
        var scribe = new CapturingScribeRenderClient();
        var evt = Event("Active", "BillingCycleChanged") with
        {
            Amount = "1589.00",
            Cadence = "year",
            DateCharged = "November 12, 2026",
            NextChargeDate = "November 12, 2027",
        };

        await HandleAsync(evt, gateway, scribe);
        await HandleAsync(evt with { EventId = Guid.NewGuid() }, gateway, scribe);

        Assert.Equal("subscription.billing_cycle_changed", gateway.Queued[0].TemplateKey);
        Assert.Equal("subscription.billing_cycle_changed.v1", scribe.LastEventKey);
        Assert.Equal("1589.00", scribe.LastVariables!["amount"]);
        Assert.Equal("year", scribe.LastVariables["cadence"]);
        Assert.Equal("November 12, 2027", scribe.LastVariables["next_charge_date"]);
        Assert.Equal(gateway.Queued[0].IdempotencyKey, gateway.Queued[1].IdempotencyKey);
        Assert.NotNull(gateway.Queued[0].IdempotencyKey);
    }

    [Fact]
    public async Task A_recurring_charge_sends_the_discount_and_what_was_charged()
    {
        var gateway = new RecordingEmailDispatchGateway();
        var scribe = new CapturingScribeRenderClient();
        var evt = Event("Active", "RecurringChargeSucceeded") with
        {
            Amount = "12.00",
            ItemDescription = "Subscription renewal",
            DiscountAmount = "3.00",
            DiscountLabel = "Promo code SPRI...0420 · 20% off",
        };

        await HandleAsync(evt, gateway, scribe);

        Assert.Equal("subscription.recurring_charge.v1", scribe.LastEventKey);
        Assert.Equal("Subscription renewal", scribe.LastVariables!["item_description"]);
        Assert.Equal("3.00", scribe.LastVariables["discount_amount"]);
        Assert.Equal("Promo code SPRI...0420 · 20% off", scribe.LastVariables["discount_label"]);
    }

    [Fact]
    public async Task A_charge_receipt_is_sent_once_per_payment()
    {
        var gateway = new RecordingEmailDispatchGateway();
        var scribe = new CapturingScribeRenderClient();
        var evt = Event("Active", "PaymentReceived") with
        {
            Amount = "$25.00",
            PaymentType = "WalletTopUp",
            SaaSPaymentId = Guid.NewGuid(),
        };

        await HandleAsync(evt, gateway, scribe);
        await HandleAsync(evt with { EventId = Guid.NewGuid() }, gateway, scribe);

        Assert.Equal("subscription.payment_receipt", gateway.Queued[0].TemplateKey);
        Assert.Equal("subscription.payment_receipt.v1", scribe.LastEventKey);
        Assert.Equal("$25.00", scribe.LastVariables!["amount"]);
        Assert.Equal("Wallet top-up", scribe.LastVariables["item_description"]);
        Assert.NotNull(gateway.Queued[0].IdempotencyKey);
        Assert.Equal(gateway.Queued[0].IdempotencyKey, gateway.Queued[1].IdempotencyKey);
    }

    [Fact]
    public async Task Email_is_rendered_with_the_recipient_language()
    {
        var scribe = new TestDoubles.RecordingScribeRenderClient();
        var locales = new FixedRecipientLocale("es", "America/Chicago");
        var evt = Event("Suspended", "RenewalChargeFailed") with
        {
            ItemDescription = null,
            PlanName = null,
            FailureCode = "card_declined",
            Consequence = "SubscriptionSuspended",
            IsFinalAttempt = true,
        };

        await SubscriptionLifecycleEmailConsumer.Handle(
            evt,
            new NotificationDispatcherHarness(emailGateway: new RecordingEmailDispatchGateway()).Dispatcher,
            scribe,
            Options.Create(Portal),
            locales,
            new FixedOffices(),
            new InMemoryUserEmailDirectoryRepository(),
            new NoOpCorrelationContext(),
            new NoOpSubscriptionEmailMetrics(),
            new FixedOfficeZone("America/New_York"),
            CancellationToken.None
        );

        Assert.Equal([evt.Email], locales.OfficeEmailLookups);
        var render = Assert.Single(scribe.Renders);
        Assert.Equal("Es", render.Language);
        Assert.Equal(new ScribeReader("es", "America/Chicago"), render.Reader);
        Assert.Equal("Tu banco rechazó el cobro.", render.Variables["friendly_reason"]);
        Assert.Equal(
            "tu suscripción se suspendió y tu equipo ya no puede iniciar sesión",
            render.Variables["suspension_effect"]
        );
        Assert.Equal("tu suscripción", render.Variables["item_description"]);
        Assert.Equal("tu plan", render.Variables["plan_name"]);
    }

    private static TenantSubscriptionEmailRequestedIntegrationEvent Event(
        string status,
        string reason,
        DateTime? accessEndsAtUtc = null
    ) =>
        new()
        {
            TenantId = Guid.NewGuid(),
            Email = "owner@acme.test",
            FirstName = "Ada",
            Status = status,
            Reason = reason,
            PlanName = "Pro",
            AccessEndsAtUtc = accessEndsAtUtc,
            RenewUrl = "https://acme.taxproffice.com",
        };

    private static Task HandleAsync(
        TenantSubscriptionEmailRequestedIntegrationEvent evt,
        RecordingEmailDispatchGateway gateway,
        CapturingScribeRenderClient scribe
    ) =>
        SubscriptionLifecycleEmailConsumer.Handle(
            evt,
            new NotificationDispatcherHarness(emailGateway: gateway).Dispatcher,
            scribe,
            Options.Create(Portal),
            FixedRecipientLocale.English,
            new FixedOffices(),
            new InMemoryUserEmailDirectoryRepository(),
            new NoOpCorrelationContext(),
            new NoOpSubscriptionEmailMetrics(),
            new FixedOfficeZone("America/New_York"),
            CancellationToken.None
        );

    private static string? Instant(object? value) =>
        Assert.IsAssignableFrom<IDictionary<string, object?>>(value)["$instant"] as string;

    /// <summary>P19: el cobro viaja como instante (Subscription/PaymentApp lo agregan sin quitar el texto viejo).</summary>
    [Fact]
    public async Task The_charge_date_travels_as_an_instant_when_the_event_has_it()
    {
        var gateway = new RecordingEmailDispatchGateway();
        var scribe = new CapturingScribeRenderClient();
        var evt = Event("Active", "RecurringCharge") with
        {
            DateCharged = "November 18, 2026",
            DateChargedAtUtc = new DateTime(2026, 11, 18, 14, 0, 0, DateTimeKind.Utc),
        };

        await HandleAsync(evt, gateway, scribe);

        Assert.Equal("2026-11-18T14:00:00.0000000Z", Instant(scribe.LastVariables!["date_charged"]));
    }

    private sealed class FixedOfficeZone(string timeZoneId) : IOfficeTimeZone
    {
        public Task<BuildingBlocks.TimeZones.ResolvedTimeZone> ResolveAsync(Guid tenantId, CancellationToken ct) =>
            Task.FromResult(BuildingBlocks.TimeZones.ResolvedTimeZone.Resolve(timeZoneId));
    }

    private sealed class NoOpCorrelationContext : ICorrelationContext
    {
        public string CorrelationId { get; private set; } = string.Empty;

        public void Set(string correlationId) => CorrelationId = correlationId;

        public IDisposable Push(string correlationId)
        {
            CorrelationId = correlationId;
            return new NoOpDisposable();
        }

        private sealed class NoOpDisposable : IDisposable
        {
            public void Dispose() { }
        }
    }

    private sealed class NoOpSubscriptionEmailMetrics : ISubscriptionEmailMetrics
    {
        public void RecordDunningEmailSent(string templateKey) { }
    }

    private sealed class CapturingScribeRenderClient : IScribeRenderClient
    {
        public Task<Result<ScribeRenderedEmail>> RenderAsync(
            string eventKey,
            Guid tenantId,
            IReadOnlyDictionary<string, object?> variables,
            ScribeRenderAudience audience,
            CancellationToken ct = default
        ) => RenderAsync(eventKey, tenantId, variables, ct);

        public Task<Result<ScribeRenderedText>> RenderTextAsync(
            string eventKey,
            Guid tenantId,
            IReadOnlyDictionary<string, object?> variables,
            CancellationToken ct = default
        ) => TestDoubles.ScribeTestDefaults.TextUnsupported();

        public string? LastEventKey { get; private set; }
        public IReadOnlyDictionary<string, object?>? LastVariables { get; private set; }

        public Task<Result<ScribeRenderedEmail>> RenderAsync(
            string eventKey,
            Guid tenantId,
            IReadOnlyDictionary<string, object?> variables,
            CancellationToken ct = default
        )
        {
            LastEventKey = eventKey;
            LastVariables = variables;
            return Task.FromResult(Result.Success(new ScribeRenderedEmail("Subject", "<p>Body</p>", null)));
        }
    }

    private sealed class RecordingEmailDispatchGateway : IEmailDispatchGateway
    {
        public List<EmailDispatchRequest> Queued { get; } = [];

        public Task<EmailDispatchResult> QueueEmailAsync(EmailDispatchRequest request, CancellationToken ct = default)
        {
            Queued.Add(request);
            return Task.FromResult(
                new EmailDispatchResult(
                    Guid.NewGuid(),
                    Guid.NewGuid(),
                    NotificationDispatchAttemptStatus.Queued,
                    null,
                    null
                )
            );
        }
    }
}
