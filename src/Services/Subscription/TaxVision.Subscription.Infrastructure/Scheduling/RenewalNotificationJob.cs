using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using BuildingBlocks.TenantTimeZones;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Application.Common;
using TaxVision.Subscription.Application.Subscriptions;
using TaxVision.Subscription.Application.Subscriptions.IntegrationEvents;
using TaxVision.Subscription.Application.Subscriptions.Renewals;
using TaxVision.Subscription.Domain.Plans;

namespace TaxVision.Subscription.Infrastructure.Scheduling;

/// <summary>
/// Cada hora, avisa (vía evento — Notification decide plantilla y destinatario) cuando faltan exactamente N días para
/// una renovación o el fin del acceso, contados en el calendario de la oficina (P28). Solo en la franja de las 9:00
/// locales: cada oficina cae una vez por día en ella, así que cada umbral se cruza una sola vez sin tabla de log.
/// Cada aviso sale por el outbox en su propia unidad (BB-3).
/// </summary>
public sealed class RenewalNotificationJob(
    IServiceScopeFactory scopeFactory,
    IDistributedLockFactory lockFactory,
    ILogger<RenewalNotificationJob> logger
) : PeriodicSubscriptionJob(scopeFactory, lockFactory, logger, TimeSpan.FromHours(1), TimeSpan.FromMinutes(5))
{
    // Dos avisos pre-vencimiento: una semana para que el admin reaccione, un día antes como última llamada.
    // Tres sería ruido y el banner en la UI ya cubre los días intermedios.
    private static readonly int[] NotifyThresholdDays = [7, 1];
    private const int BatchSize = 500;

    protected override string JobName => "renewal-notification";

    protected override async Task RunOnceAsync(IServiceProvider services, CancellationToken ct)
    {
        var subscriptions = services.GetRequiredService<ISubscriptionRepository>();
        var seats = services.GetRequiredService<ISubscriptionSeatRepository>();
        var zones = services.GetRequiredService<ITenantTimeZoneResolver>();
        var logger = services.GetRequiredService<ILogger<RenewalNotificationJob>>();
        // El job es el origen de la traza: un id por pasada, para seguir junto todo lo que publique.
        var correlationId = Guid.NewGuid().ToString("N");

        var nowUtc = DateTime.UtcNow;
        var windowEndUtc = nowUtc.AddDays(NotifyThresholdDays[0] + 1);

        // El aviso lleva el nombre del plan (no su código) y el total de la renovación.
        var plans = (await services.GetRequiredService<IPlanRepository>().GetAllAsync(ct)).ToDictionary(plan =>
            plan.Id
        );
        var subscriptionNotices = await UpcomingSubscriptionRenewalsAsync(
            subscriptions,
            services.GetRequiredService<ITenantAddOnRepository>(),
            seats,
            plans,
            correlationId,
            nowUtc,
            nowUtc.AddDays(RenewalNotice.WindowDays),
            zones,
            ct
        );
        var seatNotices = await UpcomingSeatRenewalsAsync(
            seats,
            subscriptions,
            correlationId,
            nowUtc,
            windowEndUtc,
            zones,
            ct
        );
        var endingNotices = await AccessEndingAsync(subscriptions, correlationId, nowUtc, windowEndUtc, zones, ct);

        await RunUnitsAsync(
            [.. subscriptionNotices, .. seatNotices, .. endingNotices],
            async (notice, unit, _) =>
            {
                await unit.PublishAsync(notice);
                return true;
            },
            ct
        );

        if (endingNotices.Count > 0)
            logger.LogInformation(
                "RenewalNotificationJob warned {Count} tenant(s) that their access ends soon.",
                endingNotices.Count
            );

        if (subscriptionNotices.Count + seatNotices.Count > 0)
        {
            logger.LogInformation(
                "RenewalNotificationJob notified {Subscriptions} subscription(s) and {Seats} seat(s).",
                subscriptionNotices.Count,
                seatNotices.Count
            );
        }
    }

    private static async Task<List<object>> UpcomingSubscriptionRenewalsAsync(
        ISubscriptionRepository subscriptions,
        ITenantAddOnRepository addOns,
        ISubscriptionSeatRepository seats,
        IReadOnlyDictionary<Guid, SubscriptionPlan> plans,
        string correlationId,
        DateTime nowUtc,
        DateTime windowEndUtc,
        ITenantTimeZoneResolver zones,
        CancellationToken ct
    )
    {
        var candidates = await subscriptions.GetRenewingBetweenAsync(nowUtc, windowEndUtc, BatchSize, ct);
        var notices = new List<object>();

        foreach (var subscription in candidates)
        {
            var zone = await zones.ResolveAsync(subscription.TenantId, ct);
            if (!OfficeNoticeTime.IsSendHour(nowUtc, zone))
                continue;
            var daysUntilDue = OfficeNoticeTime.DaysUntil(subscription.NextRenewalAtUtc!.Value, nowUtc, zone);
            // Anual: 30, 7 y 1 días; mensual: 7 y 1.
            if (!RenewalNotice.ShouldNotify(subscription.BillingCycle, daysUntilDue))
                continue;

            var plan = plans.GetValueOrDefault(subscription.PlanId);
            // PRICE-GAP-05: si una migración agendó otra edición para esta renovación, el aviso cotiza con esa.
            var version = PlanPricing.FindVersion(plan, RenewalNotice.PlanVersionIdForRenewal(subscription));
            var planPrice = version is null
                ? null
                : PlanPricing.ResolveBaseSubscriptionPrice(version, subscription.BillingCycle);
            long? totalCents = planPrice is { } price
                ? RenewalNotice.TotalCents(
                    price.AmountCents,
                    await addOns.GetByTenantIdAsync(subscription.TenantId, ct),
                    await seats.GetByTenantIdAsync(subscription.TenantId, ct),
                    subscription.NextRenewalAtUtc
                )
                : null;

            notices.Add(
                new SubscriptionRenewalUpcomingIntegrationEvent
                {
                    TenantId = subscription.TenantId,
                    CorrelationId = correlationId,
                    TenantSubscriptionId = subscription.Id,
                    DueAtUtc = subscription.NextRenewalAtUtc.Value,
                    DaysUntilDue = daysUntilDue,
                    PlanCode = subscription.PlanCode,
                    PlanName = plan?.Name,
                    AmountCents = totalCents,
                    Currency = planPrice?.Currency,
                    BillingCycle = subscription.BillingCycle.ToString(),
                }
            );
        }

        return notices;
    }

    /// <summary>
    /// Recordatorio de que se acerca el fin del acceso de una cancelación programada. Viaja por el canal de
    /// ciclo de vida (mismo destinatario, mismo envío) con motivo <see cref="SubscriptionChangeReason.AccessEnding"/>;
    /// la suscripción sigue Active, así que no hay transición real que publicar.
    /// </summary>
    private static async Task<List<object>> AccessEndingAsync(
        ISubscriptionRepository subscriptions,
        string correlationId,
        DateTime nowUtc,
        DateTime windowEndUtc,
        ITenantTimeZoneResolver zones,
        CancellationToken ct
    )
    {
        var candidates = await subscriptions.GetAccessEndingBetweenAsync(nowUtc, windowEndUtc, BatchSize, ct);
        var notices = new List<object>();

        foreach (var subscription in candidates)
        {
            var zone = await zones.ResolveAsync(subscription.TenantId, ct);
            if (!OfficeNoticeTime.IsSendHour(nowUtc, zone))
                continue;
            var daysBefore = OfficeNoticeTime.DaysUntil(subscription.CurrentPeriodEndUtc, nowUtc, zone);
            if (Array.IndexOf(NotifyThresholdDays, daysBefore) < 0)
                continue;

            notices.Add(
                SubscriptionStatusChangedPublishing.Reannouncement(
                    subscription,
                    SubscriptionChangeReason.AccessEnding,
                    correlationId,
                    // El de 7 y el de 1 día comparten fecha de fin: el número los distingue.
                    noticeDaysBefore: daysBefore
                )
            );
        }

        return notices;
    }

    private static async Task<List<object>> UpcomingSeatRenewalsAsync(
        ISubscriptionSeatRepository seats,
        ISubscriptionRepository subscriptions,
        string correlationId,
        DateTime nowUtc,
        DateTime windowEndUtc,
        ITenantTimeZoneResolver zones,
        CancellationToken ct
    )
    {
        var candidates = await seats.GetRenewingBetweenAsync(nowUtc, windowEndUtc, BatchSize, ct);
        var notices = new List<object>();
        // El asiento que renueva con el plan ya va en el aviso del plan, con el total del paquete.
        var plansByTenant = (await subscriptions.GetRenewingBetweenAsync(nowUtc, windowEndUtc, BatchSize, ct))
            .GroupBy(subscription => subscription.TenantId)
            .ToDictionary(group => group.Key, group => group.First());

        foreach (var seat in candidates)
        {
            if (plansByTenant.TryGetValue(seat.TenantId, out var plan) && RenewalBundle.Includes(plan, seat))
                continue;

            var zone = await zones.ResolveAsync(seat.TenantId, ct);
            if (!OfficeNoticeTime.IsSendHour(nowUtc, zone))
                continue;
            var daysUntilDue = OfficeNoticeTime.DaysUntil(seat.NextRenewalAtUtc!.Value, nowUtc, zone);
            if (Array.IndexOf(NotifyThresholdDays, daysUntilDue) < 0)
                continue;

            notices.Add(
                new SeatRenewalUpcomingIntegrationEvent
                {
                    TenantId = seat.TenantId,
                    CorrelationId = correlationId,
                    SeatId = seat.Id,
                    DueAtUtc = seat.NextRenewalAtUtc.Value,
                    DaysUntilDue = daysUntilDue,
                }
            );
        }

        return notices;
    }
}
