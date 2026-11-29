using System.Globalization;
using BuildingBlocks.Common;
using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using Microsoft.Extensions.Logging;
using TaxVision.Notification.Application.Abstractions;
using TaxVision.Notification.Application.Common;
using TaxVision.Notification.Domain.Catalog;

namespace TaxVision.Notification.Application.Consumers;

/// <summary>
/// PRC-06: una migración agendó un precio nuevo de un add-on o de un tipo de asiento para la próxima renovación de la
/// oficina. Cada administrador (owner y admins activos) recibe el aviso en su idioma, una sola vez: la clave es el
/// evento y el destinatario. Los planes no pasan por aquí: siguen con el aviso de cambio de condiciones.
/// </summary>
public static class SubscriptionPriceChangeScheduledNotificationConsumer
{
    public const string EmailEventKey = "subscription.price_change_scheduled.v1";

    private static readonly CultureInfo English = CultureInfo.GetCultureInfo("en-US");

    public static async Task Handle(
        SubscriptionPriceChangeScheduledIntegrationEvent evt,
        NotificationDispatcher dispatcher,
        ITenantOwnerProjectionRepository offices,
        IUserEmailResolver emails,
        IScribeRenderClient scribe,
        IRecipientLocale locales,
        ICorrelationContext correlation,
        ILogger<SubscriptionPriceChangeScheduledIntegrationEvent> logger,
        CancellationToken ct
    )
    {
        using (correlation.Push(Correlation.From(evt.CorrelationId, evt.EventId)))
        {
            if (evt.TenantId == Guid.Empty || !IsNoticed(evt.ConceptKind))
                return;

            var recipients = await RecipientsAsync(evt.TenantId, offices, emails, ct);
            if (recipients.Count == 0)
            {
                logger.LogWarning("Price change of {ConceptKind} has no office admin to notify.", evt.ConceptKind);
                return;
            }

            await SendAsync(evt, recipients, dispatcher, scribe, locales, correlation, ct);
        }
    }

    // Add-ons y asientos; el plan tiene su propio correo (subscription.version_change_scheduled).
    private static bool IsNoticed(string conceptKind) =>
        string.Equals(conceptKind, "AddOn", StringComparison.OrdinalIgnoreCase)
        || string.Equals(conceptKind, "Seat", StringComparison.OrdinalIgnoreCase);

    // El owner y los admins activos, una vez por dirección.
    private static async Task<List<(Guid UserId, string Address)>> RecipientsAsync(
        Guid tenantId,
        ITenantOwnerProjectionRepository offices,
        IUserEmailResolver emails,
        CancellationToken ct
    )
    {
        var owner = await offices.GetActiveOwnerUserIdAsync(tenantId, ct);
        var admins = await offices.GetActiveAdminUserIdsAsync(tenantId, ct);
        var recipients = new List<(Guid UserId, string Address)>();
        foreach (var userId in admins.Prepend(owner ?? Guid.Empty).Where(id => id != Guid.Empty).Distinct())
        {
            var address = await emails.ResolveAsync(tenantId, userId, ct);
            if (
                !string.IsNullOrWhiteSpace(address)
                && !recipients.Exists(r => string.Equals(r.Address, address.Trim(), StringComparison.OrdinalIgnoreCase))
            )
                recipients.Add((userId, address.Trim()));
        }
        return recipients;
    }

    private static async Task SendAsync(
        SubscriptionPriceChangeScheduledIntegrationEvent evt,
        List<(Guid UserId, string Address)> recipients,
        NotificationDispatcher dispatcher,
        IScribeRenderClient scribe,
        IRecipientLocale locales,
        ICorrelationContext correlation,
        CancellationToken ct
    )
    {
        // Un render por idioma; todos antes de encolar.
        var renders = new RecipientRenders(
            scribe,
            EmailEventKey,
            evt.TenantId,
            ScribeRenderAudience.Staff,
            locale => Variables(evt, locale)
        );
        var languages = new RecipientLocaleCache(locales, evt.TenantId);
        var targets = new List<NotificationTarget>(recipients.Count);
        foreach (var (userId, address) in recipients)
        {
            var locale = await languages.ForUserAsync(userId, ct);
            await renders.ForAsync(locale, ct);
            targets.Add(new NotificationTarget(userId, address, Locale: locale));
        }

        foreach (var target in targets)
            await dispatcher.DispatchAsync(
                new NotificationIntent(
                    NotificationKinds.SubscriptionStatusChanged,
                    evt.TenantId,
                    target,
                    evt.EventId,
                    nameof(SubscriptionPriceChangeScheduledIntegrationEvent),
                    evt.OccurredOn,
                    correlation.CorrelationId,
                    Email: new EmailContent(
                        EmailEventKey,
                        new Dictionary<string, object?>(),
                        TemplateKey: "subscription.price_change_scheduled",
                        IdempotencyKey: $"{evt.EventId:N}:price-change:{target.Email!.ToLowerInvariant()}",
                        Render: renders.ForAsync
                    )
                ),
                ct
            );
    }

    private static Dictionary<string, object?> Variables(
        SubscriptionPriceChangeScheduledIntegrationEvent evt,
        RecipientLocale locale
    ) =>
        new()
        {
            ["concept_name"] = ConceptName(evt, locale),
            ["quantity"] = Math.Max(1, evt.Quantity).ToString(CultureInfo.InvariantCulture),
            ["billing_cycle"] = Cycle(evt.BillingCycle, locale),
            ["current_amount"] = Money(evt.CurrentAmountCents, evt.Currency),
            ["new_amount"] = Money(evt.NewAmountCents, evt.Currency),
            ["effective_date"] = ScribeDates.Instant(evt.EffectiveAtUtc),
        };

    // El asiento se nombra por su tipo en el idioma de quien lee; el add-on, por su nombre comercial (PRC-07).
    private static string ConceptName(SubscriptionPriceChangeScheduledIntegrationEvent evt, RecipientLocale locale)
    {
        if (!string.Equals(evt.ConceptKind, "Seat", StringComparison.OrdinalIgnoreCase))
            return evt.ConceptName;

        var key = evt.ConceptCode.Trim().ToLowerInvariant() switch
        {
            "standard" => "seat_type.standard",
            "portal" => "seat_type.portal",
            "signature" => "seat_type.signature",
            "readonly" => "seat_type.read_only",
            "serviceaccount" => "seat_type.service_account",
            _ => "seat_type.other",
        };
        return EmailText.For(key, locale);
    }

    private static string Cycle(string cycle, RecipientLocale locale) =>
        cycle.Trim().ToLowerInvariant() switch
        {
            "monthly" => EmailText.For("billing_cycle.monthly", locale),
            "quarterly" => EmailText.For("billing_cycle.quarterly", locale),
            "yearly" or "annual" => EmailText.For("billing_cycle.yearly", locale),
            _ => cycle,
        };

    // "$29.00" en dólares; otra moneda, el importe con su código.
    private static string Money(long cents, string currency)
    {
        var amount = cents / 100m;
        return string.IsNullOrWhiteSpace(currency) || string.Equals(currency, "USD", StringComparison.OrdinalIgnoreCase)
            ? amount.ToString("C", English)
            : $"{amount.ToString("N2", English)} {currency.ToUpperInvariant()}";
    }
}
