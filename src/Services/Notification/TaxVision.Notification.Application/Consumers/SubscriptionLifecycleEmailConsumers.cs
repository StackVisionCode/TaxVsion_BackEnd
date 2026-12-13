using System.Globalization;
using BuildingBlocks.Common;
using BuildingBlocks.Messaging.AuthIntegrationEvents;
using BuildingBlocks.Messaging.PaymentAppIntegrationEvents;
using BuildingBlocks.TimeZones;
using Microsoft.Extensions.Options;
using TaxVision.Notification.Application.Abstractions;
using TaxVision.Notification.Application.Common;
using TaxVision.Notification.Domain.Catalog;
using TaxVision.Notification.Domain.Notifications;

namespace TaxVision.Notification.Application.Consumers;

/// <summary>
/// Envía los emails de ciclo de vida de la suscripción (plan de Expiración/Dunning, Fase 3): pago
/// fallido/gracia, suspendido, expirado y reactivado. Auth ya resolvió el destinatario y publicó
/// <see cref="TenantSubscriptionEmailRequestedIntegrationEvent"/>; acá solo se elige el template por
/// <c>Status</c>, se renderiza en Scribe y se despacha. Molde: <c>OnboardingPaymentFailedNotificationConsumer</c>.
/// </summary>
public static class SubscriptionLifecycleEmailConsumer
{
    public static async Task Handle(
        TenantSubscriptionEmailRequestedIntegrationEvent evt,
        NotificationDispatcher dispatcher,
        IScribeRenderClient scribeClient,
        IOptions<PortalOptions> portal,
        IRecipientLocale locales,
        ITenantOwnerProjectionRepository offices,
        IUserEmailDirectoryRepository directory,
        ICorrelationContext correlation,
        ISubscriptionEmailMetrics metrics,
        IOfficeTimeZone zones,
        CancellationToken ct
    )
    {
        var (eventKey, templateKey) = ResolveTemplate(evt.Status, evt.Reason);
        if (eventKey is null || templateKey is null)
            return;

        // Los "faltan N días" se cuentan en el calendario de la oficina.
        var zone = await zones.ResolveAsync(evt.TenantId, ct);
        var nowUtc = DateTime.UtcNow;

        using (correlation.Push(Correlation.From(evt.CorrelationId, evt.EventId)))
        {
            // Auth solo manda el correo del dueño o admin: su idioma y su preferencia salen del usuario de la oficina
            // con esa dirección (sin él, inglés y sin preferencia).
            var locale = await locales.ForOfficeEmailAsync(evt.TenantId, evt.Email, ct);
            var userId = await OfficeEmailUsers.FindAsync(evt.TenantId, evt.Email, offices, directory, ct);
            var render = (
                await scribeClient.RenderForRecipientAsync(
                    eventKey,
                    evt.TenantId,
                    new Dictionary<string, object?>
                    {
                        ["first_name"] = evt.FirstName,
                        ["plan_name"] = evt.PlanName ?? EmailText.For("plan.fallback", locale),
                        ["renew_url"] = evt.RenewUrl,
                        ["manage_url"] = evt.ManageUrl ?? evt.RenewUrl,
                        ["access_ends_date"] = Typed(evt.AccessEndsAtUtc),
                        ["days_until_end"] = DaysUntil(evt.AccessEndsAtUtc, nowUtc, zone),
                        ["days_until_renewal"] = evt.NextRenewalAtUtc is null
                            ? evt.DaysUntilRenewal?.ToString(CultureInfo.InvariantCulture) ?? ""
                            : DaysUntil(evt.NextRenewalAtUtc, nowUtc, zone),
                        ["renewal_date"] = Typed(evt.NextRenewalAtUtc),
                        ["failure_reason"] = evt.FailureCode ?? string.Empty,
                        // Variables para cobro recurrente, mandate y cambio de preferencia.
                        ["amount"] = evt.Amount ?? string.Empty,
                        ["card_brand"] = CardBrandNames.Display(evt.CardBrand),
                        ["card_last4"] = evt.CardLast4 ?? "----",
                        ["receipt_url"] = evt.ReceiptUrl ?? string.Empty,
                        // Descuento del cobro automático; vacío sin descuento.
                        ["discount_amount"] = evt.DiscountAmount ?? string.Empty,
                        ["discount_label"] = evt.DiscountLabel ?? string.Empty,
                        ["new_mode"] = evt.NewMode ?? string.Empty,
                        ["cadence"] = evt.Cadence ?? "month",
                        // Eventos de antes traen solo el texto ya formateado: se respeta tal cual.
                        ["date_charged"] =
                            (object?)ScribeDates.Instant(evt.DateChargedAtUtc) ?? evt.DateCharged ?? string.Empty,
                        ["next_charge_date"] =
                            (object?)ScribeDates.Instant(evt.NextChargeAtUtc) ?? evt.NextChargeDate ?? string.Empty,
                        // Cobro automático de renovación fallido: uno por intento.
                        ["item_description"] = evt.PaymentType is null
                            ? evt.ItemDescription ?? evt.PlanName ?? EmailText.For("subscription.item_fallback", locale)
                            : ChargeItemNames.Describe(evt.PaymentType, evt.ItemDescription, evt.Quantity, locale),
                        ["has_card"] = !string.IsNullOrWhiteSpace(evt.CardLast4),
                        ["attempt_number"] = evt.AttemptNumber?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                        ["max_attempts"] = evt.MaxAttempts?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                        ["is_final"] = evt.IsFinalAttempt,
                        ["next_retry_date"] = Typed(evt.NextAttemptAtUtc),
                        ["friendly_reason"] = ChargeFailureReasons.Describe(evt.FailureCode, locale.Language),
                        ["suspension_effect"] = ChargeFailureConsequences.Describe(
                            evt.Consequence,
                            evt.ItemDescription,
                            locale.Language
                        ),
                        // Cambio de condiciones del plan agendado por una migración.
                        ["change_date"] = Typed(evt.VersionChangeEffectiveAtUtc),
                        // PRC-06: el resumen (precio incluido) en el idioma de quien lee.
                        ["change_summary"] = VersionChangeSummaryText.For(evt.VersionChangeSummary, locale.Language),
                    },
                    ScribeRenderAudience.Staff,
                    locale,
                    ct
                )
            ).EnsureRendered(eventKey);

            var summary = await dispatcher.DispatchAsync(
                new NotificationIntent(
                    // La renovación próxima respeta la preferencia; el resto de avisos de la suscripción es obligatorio.
                    string.Equals(evt.Reason, "RenewalUpcoming", StringComparison.OrdinalIgnoreCase)
                        ? NotificationKinds.SubscriptionRenewalUpcoming
                        : NotificationKinds.SubscriptionStatusChanged,
                    evt.TenantId,
                    new NotificationTarget(userId, evt.Email, Locale: locale),
                    evt.EventId,
                    "auth.tenant_subscription_email_requested.v1",
                    evt.OccurredOn,
                    correlation.CorrelationId,
                    Email: new EmailContent(
                        eventKey,
                        new Dictionary<string, object?>(),
                        TemplateKey: templateKey,
                        // El recordatorio lo publica un job: cada pasada trae un EventId nuevo, así que la
                        // deduplicación por evento no sirve. La clave se ancla al tenant y a la fecha de fin.
                        IdempotencyKey: templateKey switch
                        {
                            // El de 7 y el de 1 día comparten fecha de fin; un evento viejo sin número, la clave de antes.
                            "subscription.access_ending" => evt.NoticeDaysBefore is { } daysBefore
                                ? $"{evt.TenantId:N}:access-ending:{evt.AccessEndsAtUtc:yyyyMMdd}:{daysBefore}d"
                                : $"{evt.TenantId:N}:access-ending:{evt.AccessEndsAtUtc:yyyyMMdd}",
                            "subscription.renewal_upcoming" =>
                                $"{evt.TenantId:N}:renewal-upcoming:{evt.NextRenewalAtUtc:yyyyMMdd}:{evt.DaysUntilRenewal}",
                            // Un correo por intento: un reenvío del mismo aviso no lo repite.
                            // Un aviso por migración: un reenvío del evento no lo repite.
                            // Un aviso por cambio: el mismo ciclo y la misma próxima fecha no se repiten.
                            "subscription.billing_cycle_changed" =>
                                $"{evt.TenantId:N}:cycle-change:{evt.Cadence}:{evt.NextChargeDate}",
                            // Un aviso por fecha de fin nueva.
                            "subscription.period_extended" =>
                                $"{evt.TenantId:N}:period-extended:{evt.AccessEndsAtUtc:yyyyMMddHHmm}",
                            // PW-05: un aviso por propuesta (cada una vence en su propio momento).
                            "subscription.operator_plan_change_proposed" =>
                                $"{evt.TenantId:N}:operator-plan-change:{evt.AccessEndsAtUtc:yyyyMMddHHmmss}",
                            "subscription.version_change_scheduled" when evt.MigrationId is { } migrationId =>
                                $"{evt.TenantId:N}:version-change:{migrationId:N}",
                            "subscription.recurring_charge_failed" when evt.SaaSPaymentId is { } paymentId =>
                                $"{paymentId:N}:attempt-{evt.AttemptNumber}:{evt.Email.Trim().ToLowerInvariant()}",
                            // Un recibo por cobro.
                            "subscription.payment_receipt" when evt.SaaSPaymentId is { } chargeId =>
                                $"{chargeId:N}:receipt:{evt.Email.Trim().ToLowerInvariant()}",
                            _ => null,
                        },
                        Render: (_, _) => Task.FromResult(render)
                    )
                ),
                ct
            );

            if (summary.Channels[NotificationChannel.Email] == ChannelOutcome.Queued)
                metrics.RecordDunningEmailSent(templateKey);
        }
    }

    private static (string? EventKey, string? TemplateKey) ResolveTemplate(string status, string reason)
    {
        // Cancelar al fin del período deja la suscripción Active: el aviso se reconoce por el motivo.
        if (
            string.Equals(status, "Active", StringComparison.OrdinalIgnoreCase)
            && string.Equals(reason, "CancellationScheduled", StringComparison.OrdinalIgnoreCase)
        )
            return ("subscription.cancellation_scheduled.v1", "subscription.cancellation_scheduled");

        // Cambian las condiciones del plan (migración de edición): no es una transición de estado.
        if (string.Equals(reason, "VersionChangeScheduled", StringComparison.OrdinalIgnoreCase))
            return ("subscription.version_change_scheduled.v1", "subscription.version_change_scheduled");

        // Cambio de ciclo (a anual al pagarse, a mensual al agendarse): no es una transición de estado.
        if (string.Equals(reason, "BillingCycleChanged", StringComparison.OrdinalIgnoreCase))
            return ("subscription.billing_cycle_changed.v1", "subscription.billing_cycle_changed");

        // El operador extendió el período pagado: lleva la nueva fecha de fin.
        if (string.Equals(reason, "PeriodExtended", StringComparison.OrdinalIgnoreCase))
            return ("subscription.period_extended.v1", "subscription.period_extended");

        // PW-05: TaxOffix propuso un cambio de plan; la oficina lo aprueba o rechaza en el CRM.
        if (string.Equals(reason, "OperatorPlanChangeProposed", StringComparison.OrdinalIgnoreCase))
            return ("subscription.operator_plan_change_proposed.v1", "subscription.operator_plan_change_proposed");

        // Recordatorio de que se acerca el fin: lo publica un job, no una transición.
        if (
            string.Equals(status, "Active", StringComparison.OrdinalIgnoreCase)
            && string.Equals(reason, "AccessEnding", StringComparison.OrdinalIgnoreCase)
        )
            return ("subscription.access_ending.v1", "subscription.access_ending");

        // Cobro automático de renovación fallido (plan, asiento o add-on): uno por intento. Va antes del
        // estado porque el último intento llega con la suscripción ya suspendida y ese correo lo explica.
        if (string.Equals(reason, "RenewalChargeFailed", StringComparison.OrdinalIgnoreCase))
            return ("subscription.recurring_charge_failed.v1", "subscription.recurring_charge_failed");

        // Recordatorio pre-vencimiento (7 o 1 día). Lo publica RenewalNotificationJob y Auth lo re-emite.
        if (string.Equals(reason, "RenewalUpcoming", StringComparison.OrdinalIgnoreCase))
            return ("subscription.renewal_upcoming.v1", "subscription.renewal_upcoming");

        // Recibo de un cobro confirmado (recarga, complemento, asientos, plan).
        if (string.Equals(reason, SaaSPaymentSucceededIntegrationEvent.EmailReason, StringComparison.OrdinalIgnoreCase))
            return ("subscription.payment_receipt.v1", "subscription.payment_receipt");

        // Cobros recurrentes y cambios de preferencia no son transiciones de estado:
        // viajan por el mismo canal para reusar la resolución de destinatario y el envío.
        if (string.Equals(reason, "RecurringChargeSucceeded", StringComparison.OrdinalIgnoreCase))
            return ("subscription.recurring_charge.v1", "subscription.recurring_charge");
        if (string.Equals(reason, "RecurringChargeFailed", StringComparison.OrdinalIgnoreCase))
            return ("subscription.recurring_charge_failed.v1", "subscription.recurring_charge_failed");
        if (string.Equals(reason, "BillingModeChanged", StringComparison.OrdinalIgnoreCase))
            return ("subscription.billing_mode_changed.v1", "subscription.billing_mode_changed");
        if (string.Equals(reason, "MandateCreated", StringComparison.OrdinalIgnoreCase))
            return ("subscription.mandate_created.v1", "subscription.mandate_created");

        return status.ToLowerInvariant() switch
        {
            "suspended" => ("subscription.suspended.v1", "subscription.suspended"),
            "expired" => ("subscription.expired.v1", "subscription.expired"),
            "active" => ("subscription.reactivated.v1", "subscription.reactivated"),
            _ => (null, null),
        };
    }

    private static string DaysUntil(DateTime? value, DateTime nowUtc, ResolvedTimeZone zone) =>
        value is { } date ? OfficeDays.Until(date, nowUtc, zone).ToString(CultureInfo.InvariantCulture) : string.Empty;

    // Sin fecha va vacío, como antes: las plantillas preguntan por "".
    private static object Typed(DateTime? value) => (object?)ScribeDates.Instant(value) ?? string.Empty;
}
