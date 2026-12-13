using System.Globalization;
using BuildingBlocks.Common;
using BuildingBlocks.Messaging.AuthIntegrationEvents;
using BuildingBlocks.Messaging.PaymentAppIntegrationEvents;
using BuildingBlocks.TimeZones;
using BuildingBlocks.TimeZones.Formatting;
using TaxVision.Notification.Application.Abstractions;
using TaxVision.Notification.Application.Common;
using TaxVision.Notification.Domain.Catalog;

namespace TaxVision.Notification.Application.Consumers;

public static class SubscriptionLifecycleInAppConsumer
{
    public static async Task Handle(
        TenantSubscriptionEmailRequestedIntegrationEvent evt,
        NotificationDispatcher dispatcher,
        IRecipientResolver resolver,
        ICorrelationContext correlation,
        IOfficeTimeZone zones,
        CancellationToken ct
    )
    {
        // El recibo de un cobro va solo por correo: la campana de suscripción pide una acción y aquí no hay ninguna.
        if (
            string.Equals(
                evt.Reason,
                SaaSPaymentSucceededIntegrationEvent.EmailReason,
                StringComparison.OrdinalIgnoreCase
            )
        )
            return;

        // Las fechas de la campana van en el día de la oficina, no en el UTC.
        var zone = await zones.ResolveAsync(evt.TenantId, ct);

        using (correlation.Push(Correlation.From(evt.CorrelationId, evt.EventId)))
        {
            var recipients = await BillingNotificationRecipients.ResolveOwnerAndSubscribersAsync(
                evt.TenantId,
                resolver,
                ct
            );
            var renewal = string.Equals(evt.Reason, "RenewalUpcoming", StringComparison.OrdinalIgnoreCase);
            var kind = renewal
                ? NotificationKinds.SubscriptionRenewalUpcoming
                : NotificationKinds.SubscriptionStatusChanged;
            var title =
                renewal ? "Subscription renewal coming up"
                : IsChargeFailure(evt) ? ChargeFailureTitle(evt)
                : SubscriptionTitle(evt.Status, evt.Reason);

            await BillingNotificationPublisher.RecordAsync(
                dispatcher,
                recipients,
                evt.TenantId,
                evt.EventId,
                correlation.CorrelationId,
                kind,
                "auth.tenant_subscription_email_requested.v1",
                evt.OccurredOn,
                title,
                SubscriptionBody(evt, zone),
                evt.TenantId.ToString(),
                new Dictionary<string, string>
                {
                    ["status"] = evt.Status,
                    ["reason"] = evt.Reason,
                    ["daysUntilRenewal"] = evt.DaysUntilRenewal?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                },
                // El GroupKey incluye el reason para que un "RenewalUpcoming" posterior no
                // reagrupe sobre un "RecurringChargeFailed" sin leer: cada motivo mantiene su
                // propia fila en la bandeja.
                $"billing:subscription:{evt.TenantId:N}:{BillingGroupToken(evt.Reason)}",
                ct
            );
        }
    }

    private static string BillingGroupToken(string reason) =>
        string.IsNullOrWhiteSpace(reason) ? "status" : reason.Trim().ToLowerInvariant();

    private static string SubscriptionTitle(string status, string reason)
    {
        if (string.Equals(reason, "CancellationScheduled", StringComparison.OrdinalIgnoreCase))
            return "Subscription cancellation scheduled";
        if (string.Equals(reason, "VersionChangeScheduled", StringComparison.OrdinalIgnoreCase))
            return "Your plan terms will change";
        if (string.Equals(reason, "PeriodExtended", StringComparison.OrdinalIgnoreCase))
            return "Your subscription was extended";
        if (string.Equals(reason, "OperatorPlanChangeProposed", StringComparison.OrdinalIgnoreCase))
            return "Plan change waiting for your approval";
        if (string.Equals(reason, "AccessEnding", StringComparison.OrdinalIgnoreCase))
            return "Subscription access ending soon";
        if (string.Equals(reason, "RecurringChargeFailed", StringComparison.OrdinalIgnoreCase))
            return "Subscription payment failed";
        if (string.Equals(reason, "RecurringChargeSucceeded", StringComparison.OrdinalIgnoreCase))
            return "Subscription payment received";
        return $"Subscription {status.ToLowerInvariant()}";
    }

    private static bool IsChargeFailure(TenantSubscriptionEmailRequestedIntegrationEvent evt) =>
        string.Equals(evt.Reason, "RenewalChargeFailed", StringComparison.OrdinalIgnoreCase);

    private static string ChargeFailureTitle(TenantSubscriptionEmailRequestedIntegrationEvent evt) =>
        evt.IsFinalAttempt ? "Payment failed — action required" : "Payment attempt failed";

    private static string SubscriptionBody(TenantSubscriptionEmailRequestedIntegrationEvent evt, ResolvedTimeZone zone)
    {
        if (IsChargeFailure(evt))
        {
            var what = $"We couldn't charge {evt.Amount} for your {evt.ItemDescription ?? "subscription"}.";
            return evt.IsFinalAttempt || evt.NextAttemptAtUtc is null
                ? $"{what} Complete the payment in Manage subscription to restore access."
                : $"{what} We'll try again on {ZonedTimeFormatter.Date(evt.NextAttemptAtUtc.Value, zone)}.";
        }

        if (string.Equals(evt.Reason, "VersionChangeScheduled", StringComparison.OrdinalIgnoreCase))
        {
            var when = evt.VersionChangeEffectiveAtUtc is { } effective
                ? ZonedTimeFormatter.Date(effective, zone)
                : null;
            return $"Starting {when ?? "your next renewal"}: {evt.VersionChangeSummary}.";
        }

        if (
            string.Equals(evt.Reason, "PeriodExtended", StringComparison.OrdinalIgnoreCase)
            && evt.AccessEndsAtUtc is { } newEnd
        )
            return $"Your current period now ends on {ZonedTimeFormatter.Date(newEnd, zone)}.";

        if (
            string.Equals(evt.Reason, "OperatorPlanChangeProposed", StringComparison.OrdinalIgnoreCase)
            && evt.AccessEndsAtUtc is { } approveBy
        )
            return $"TaxOffix proposed {evt.ItemDescription} for {evt.Amount}. Approve or reject it in Plans before {ZonedTimeFormatter.Date(approveBy, zone)}; nothing is charged until you approve.";

        return evt.DaysUntilRenewal is { } days
            ? $"Your subscription renews in {days} day{(days == 1 ? string.Empty : "s")}."
            : "Review your billing settings for details.";
    }
}
