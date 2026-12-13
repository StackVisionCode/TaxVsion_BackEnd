using System.Globalization;
using BuildingBlocks.Common;
using BuildingBlocks.Messaging.CampaignsIntegrationEvents;
using BuildingBlocks.Messaging.WalletIntegrationEvents;
using TaxVision.Notification.Application.Common;
using TaxVision.Notification.Domain.Catalog;

namespace TaxVision.Notification.Application.Consumers;

/// <summary>El saldo bajó del umbral: correo y campana a quien maneja el Wallet. Una vez por cruce (lo asegura el Wallet).</summary>
public static class WalletLowBalanceNotificationConsumer
{
    public const string EmailEventKey = "wallet.low_balance.v1";

    public static async Task Handle(
        WalletLowBalanceIntegrationEvent evt,
        WalletAlertSender sender,
        ICorrelationContext correlation,
        CancellationToken ct
    )
    {
        using (correlation.Push(Correlation.From(evt.CorrelationId, evt.EventId)))
        {
            var available = WalletAlertSender.FromMicros(evt.AvailableMicros, evt.Currency);
            var threshold = WalletAlertSender.FromMicros(evt.ThresholdMicros, evt.Currency);
            var crm = await sender.StaffBaseAsync(evt.TenantId, ct);
            var alert = new WalletAlert(
                evt.TenantId,
                evt.EventId,
                evt.OccurredOn,
                "wallet.low-balance.v1",
                NotificationKinds.WalletLowBalance,
                EmailEventKey,
                evt.EventId.ToString("N"),
                "Your wallet balance is low",
                $"Your Wallet has {available} left, below your {threshold} alert threshold. Add funds to keep messages sending.",
                new Dictionary<string, object?>
                {
                    ["available_label"] = available,
                    ["threshold_label"] = threshold,
                    ["wallet_url"] = crm + WalletAlertSender.WalletPath,
                    ["settings_url"] = crm + WalletAlertSender.SettingsPath,
                },
                evt.TenantId.ToString(),
                $"wallet:low-balance:{evt.TenantId:N}"
            );
            await sender.SendAsync(alert, await sender.RecipientsAsync(evt.TenantId, ct), ct);
        }
    }
}

/// <summary>Recibo de una recarga automática: monto, método, saldo después y hora en la zona de la oficina.</summary>
public static class WalletAutoRechargeSucceededNotificationConsumer
{
    public const string EmailEventKey = "wallet.auto_recharge_succeeded.v1";

    public static async Task Handle(
        WalletAutoRechargeSucceededIntegrationEvent evt,
        WalletAlertSender sender,
        ICorrelationContext correlation,
        CancellationToken ct
    )
    {
        using (correlation.Push(Correlation.From(evt.CorrelationId, evt.EventId)))
        {
            var amount = WalletAlertSender.FromCents(evt.AmountCents, evt.Currency);
            var after = WalletAlertSender.FromMicros(evt.AvailableAfterMicros, evt.Currency);
            var crm = await sender.StaffBaseAsync(evt.TenantId, ct);
            var alert = new WalletAlert(
                evt.TenantId,
                evt.EventId,
                evt.OccurredOn,
                "wallet.auto-recharge.succeeded.v1",
                NotificationKinds.WalletAutoRechargeSucceeded,
                EmailEventKey,
                evt.TopUpId.ToString("N"),
                "Automatic recharge completed",
                $"We added {amount} to your Wallet using {evt.MethodLabel}. New balance: {after}.",
                new Dictionary<string, object?>
                {
                    ["amount_label"] = amount,
                    ["method_label"] = evt.MethodLabel,
                    ["balance_after_label"] = after,
                    ["charged_at"] = ScribeDates.Instant(evt.OccurredOn),
                    ["wallet_url"] = crm + WalletAlertSender.WalletPath,
                    ["settings_url"] = crm + WalletAlertSender.SettingsPath,
                },
                evt.TopUpId.ToString(),
                $"wallet:auto-recharge:{evt.TopUpId:N}:succeeded"
            );
            await sender.SendAsync(alert, await sender.RecipientsAsync(evt.TenantId, ct), ct);
        }
    }
}

/// <summary>La recarga automática quedó en pausa: por qué, que no reintenta sola y dónde revisarla.</summary>
public static class WalletAutoRechargePausedNotificationConsumer
{
    public const string EmailEventKey = "wallet.auto_recharge_paused.v1";

    public static async Task Handle(
        WalletAutoRechargePausedIntegrationEvent evt,
        WalletAlertSender sender,
        ICorrelationContext correlation,
        CancellationToken ct
    )
    {
        using (correlation.Push(Correlation.From(evt.CorrelationId, evt.EventId)))
        {
            var amount = WalletAlertSender.FromCents(evt.AmountCents, evt.Currency);
            var reason = Reason(evt.Reason, evt.MethodLabel, amount);
            var delivery = evt.TopUpId ?? evt.EventId;
            var settingsUrl = await sender.StaffBaseAsync(evt.TenantId, ct) + WalletAlertSender.SettingsPath;
            var alert = new WalletAlert(
                evt.TenantId,
                evt.EventId,
                evt.OccurredOn,
                "wallet.auto-recharge.paused.v1",
                NotificationKinds.WalletAutoRechargePaused,
                EmailEventKey,
                delivery.ToString("N"),
                "Automatic recharge is paused",
                $"{reason} It won't retry on its own. Review it in Settings → Wallet.",
                Variables(reason),
                (evt.TopUpId ?? evt.TenantId).ToString(),
                $"wallet:auto-recharge:paused:{delivery:N}",
                // El motivo, en el idioma de quien lee el correo.
                locale => Variables(Reason(evt.Reason, evt.MethodLabel, amount, locale.Language))
            );
            await sender.SendAsync(alert, await sender.RecipientsAsync(evt.TenantId, ct), ct);

            Dictionary<string, object?> Variables(string reasonText) =>
                new()
                {
                    ["reason_text"] = reasonText,
                    ["amount_label"] = amount,
                    ["method_label"] = evt.MethodLabel,
                    ["settings_url"] = settingsUrl,
                };
        }
    }

    internal static string Reason(string reason, string method, string amount, string? language = null) =>
        EmailText.For(
            reason switch
            {
                "PaymentFailed" => "wallet.paused.payment_failed",
                "MethodUnavailable" => "wallet.paused.method_unavailable",
                _ => "wallet.paused.other",
            },
            language,
            new Dictionary<string, string> { ["method"] = method, ["amount"] = amount }
        );
}

/// <summary>Se llegó al tope diario de recargas automáticas: no pausa, sigue mañana.</summary>
public static class WalletAutoRechargeDailyLimitReachedNotificationConsumer
{
    public const string EmailEventKey = "wallet.auto_recharge_daily_limit.v1";

    public static async Task Handle(
        WalletAutoRechargeDailyLimitReachedIntegrationEvent evt,
        WalletAlertSender sender,
        ICorrelationContext correlation,
        CancellationToken ct
    )
    {
        using (correlation.Push(Correlation.From(evt.CorrelationId, evt.EventId)))
        {
            var amount = WalletAlertSender.FromCents(evt.AmountCents, evt.Currency);
            var limit = evt.DailyLimit.ToString(CultureInfo.InvariantCulture);
            var alert = new WalletAlert(
                evt.TenantId,
                evt.EventId,
                evt.OccurredOn,
                "wallet.auto-recharge.daily-limit.v1",
                NotificationKinds.WalletAutoRechargeDailyLimitReached,
                EmailEventKey,
                evt.EventId.ToString("N"),
                "Daily automatic recharge limit reached",
                $"Your Wallet reached its limit of {limit} automatic recharges today ({amount} each). It continues tomorrow.",
                new Dictionary<string, object?>
                {
                    ["daily_limit"] = limit,
                    ["amount_label"] = amount,
                    ["settings_url"] = await sender.StaffBaseAsync(evt.TenantId, ct) + WalletAlertSender.SettingsPath,
                },
                evt.TenantId.ToString(),
                $"wallet:auto-recharge:daily-limit:{evt.EventId:N}"
            );
            await sender.SendAsync(alert, await sender.RecipientsAsync(evt.TenantId, ct), ct);
        }
    }
}

/// <summary>PW-09: el reembolso o la disputa de una recarga dejó deuda y el Wallet se congeló: cuánto falta y cómo salir.</summary>
public static class WalletFrozenNotificationConsumer
{
    public const string EmailEventKey = "wallet.frozen.v1";

    public static async Task Handle(
        WalletFrozenIntegrationEvent evt,
        WalletAlertSender sender,
        ICorrelationContext correlation,
        CancellationToken ct
    )
    {
        using (correlation.Push(Correlation.From(evt.CorrelationId, evt.EventId)))
        {
            var owed = WalletAlertSender.FromMicros(evt.ShortfallMicros, evt.Currency);
            var alert = new WalletAlert(
                evt.TenantId,
                evt.EventId,
                evt.OccurredOn,
                "wallet.frozen.v1",
                NotificationKinds.WalletFrozen,
                EmailEventKey,
                evt.EventId.ToString("N"),
                "Your wallet is frozen",
                $"A wallet payment was refunded or disputed, so your balance is {owed} below zero. "
                    + "Add funds to cover it and messages will send again.",
                new Dictionary<string, object?>
                {
                    ["owed_label"] = owed,
                    ["wallet_url"] = await sender.StaffBaseAsync(evt.TenantId, ct) + WalletAlertSender.WalletPath,
                },
                evt.TenantId.ToString(),
                $"wallet:frozen:{evt.TenantId:N}"
            );
            await sender.SendAsync(alert, await sender.RecipientsAsync(evt.TenantId, ct), ct);
        }
    }
}

/// <summary>PW-06 (D-39): una campaña agendada no salió por falta de saldo; sale sola si la oficina recarga a tiempo.</summary>
public static class WalletCampaignPausedNotificationConsumer
{
    public const string EmailEventKey = "wallet.campaign_paused.v1";

    public static async Task Handle(
        CampaignSchedulePausedNoFundsIntegrationEvent evt,
        WalletAlertSender sender,
        ICorrelationContext correlation,
        CancellationToken ct
    )
    {
        using (correlation.Push(Correlation.From(evt.CorrelationId, evt.EventId)))
        {
            var campaign = string.IsNullOrWhiteSpace(evt.CampaignName) ? "Untitled campaign" : evt.CampaignName.Trim();
            var days = (evt.ResumesUntilUtc.Date - evt.OccurredOn.Date).Days.ToString(CultureInfo.InvariantCulture);
            var alert = new WalletAlert(
                evt.TenantId,
                evt.EventId,
                evt.OccurredOn,
                "campaign.schedule_paused_no_funds.v1",
                NotificationKinds.WalletCampaignPaused,
                EmailEventKey,
                evt.EventId.ToString("N"),
                "A scheduled campaign is paused",
                $"\"{campaign}\" didn't send because your Wallet doesn't have enough funds. "
                    + $"Add funds within {days} days and it sends automatically.",
                new Dictionary<string, object?>
                {
                    ["campaign_name"] = campaign,
                    ["resume_until"] = ScribeDates.Instant(evt.ResumesUntilUtc),
                    ["wallet_url"] = await sender.StaffBaseAsync(evt.TenantId, ct) + WalletAlertSender.WalletPath,
                },
                evt.CampaignId.ToString(),
                $"wallet:campaign-paused:{evt.ScheduleId:N}"
            );
            await sender.SendAsync(alert, await sender.RecipientsAsync(evt.TenantId, ct), ct);
        }
    }
}

/// <summary>PW-15 (D-20): suben precios del Wallet; la oficina lo sabe antes de que rijan, con los importes y la fecha.</summary>
public static class WalletPriceIncreaseScheduledNotificationConsumer
{
    public const string EmailEventKey = "wallet.price_increase_scheduled.v1";

    public static async Task Handle(
        WalletPriceIncreaseScheduledIntegrationEvent evt,
        WalletAlertSender sender,
        ICorrelationContext correlation,
        CancellationToken ct
    )
    {
        using (correlation.Push(Correlation.From(evt.CorrelationId, evt.EventId)))
        {
            var changes = string.Join("; ", evt.Increases.Select(Change));
            var startsOn = evt.EffectiveFromUtc.ToString("MMMM d, yyyy", CultureInfo.InvariantCulture);
            var version = evt.PriceBookVersion.ToString(CultureInfo.InvariantCulture);
            var alert = new WalletAlert(
                evt.TenantId,
                evt.EventId,
                evt.OccurredOn,
                "wallet.price-increase.scheduled.v1",
                NotificationKinds.WalletPriceIncreaseScheduled,
                EmailEventKey,
                $"{evt.TenantId:N}:{version}",
                "Message prices are going up",
                $"New prices per message start on {startsOn}: {changes}.",
                new Dictionary<string, object?>
                {
                    ["changes_label"] = changes,
                    ["effective_date"] = ScribeDates.Instant(evt.EffectiveFromUtc),
                    ["wallet_url"] = await sender.StaffBaseAsync(evt.TenantId, ct) + WalletAlertSender.WalletPath,
                },
                evt.TenantId.ToString(),
                $"wallet:price-increase:{evt.TenantId:N}:{version}"
            );
            await sender.SendAsync(alert, await sender.RecipientsAsync(evt.TenantId, ct), ct);
        }
    }

    private static string Change(WalletPriceIncrease increase) =>
        $"{Label(increase.Channel)} {Price(increase.CurrentMicros)} → {Price(increase.NewMicros)}";

    internal static string Label(string channel) => channel == "Sms" ? "SMS" : channel;

    // El precio por mensaje va en micros: con dos decimales, $0.0119 y $0.0124 se verían iguales.
    internal static string Price(long micros) =>
        (micros / 1_000_000m).ToString("$0.00####", CultureInfo.InvariantCulture);
}

/// <summary>La suba que se avisó no se aplicará: la oficina lo sabe con lo que sigue pagando.</summary>
public static class WalletPriceIncreaseCancelledNotificationConsumer
{
    public const string EmailEventKey = "wallet.price_increase_cancelled.v1";

    public static async Task Handle(
        WalletPriceIncreaseCancelledIntegrationEvent evt,
        WalletAlertSender sender,
        ICorrelationContext correlation,
        CancellationToken ct
    )
    {
        using (correlation.Push(Correlation.From(evt.CorrelationId, evt.EventId)))
        {
            var prices = string.Join(
                "; ",
                evt.Prices.Select(price =>
                    $"{WalletPriceIncreaseScheduledNotificationConsumer.Label(price.Channel)} {WalletPriceIncreaseScheduledNotificationConsumer.Price(price.Micros)}"
                )
            );
            var plannedFor = evt.PlannedForUtc.ToString("MMMM d, yyyy", CultureInfo.InvariantCulture);
            var version = evt.PriceBookVersion.ToString(CultureInfo.InvariantCulture);
            var alert = new WalletAlert(
                evt.TenantId,
                evt.EventId,
                evt.OccurredOn,
                "wallet.price-increase.cancelled.v1",
                NotificationKinds.WalletPriceIncreaseCancelled,
                EmailEventKey,
                $"{evt.TenantId:N}:{version}",
                "The message price increase is cancelled",
                $"The increase planned for {plannedFor} won't happen. Price per message: {prices}.",
                new Dictionary<string, object?>
                {
                    ["prices_label"] = prices,
                    ["planned_date"] = ScribeDates.Instant(evt.PlannedForUtc),
                    ["wallet_url"] = await sender.StaffBaseAsync(evt.TenantId, ct) + WalletAlertSender.WalletPath,
                },
                evt.TenantId.ToString(),
                $"wallet:price-increase-cancelled:{evt.TenantId:N}:{version}"
            );
            await sender.SendAsync(alert, await sender.RecipientsAsync(evt.TenantId, ct), ct);
        }
    }
}
