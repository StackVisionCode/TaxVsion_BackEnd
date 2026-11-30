using BuildingBlocks.Jobs;
using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Application.Common;
using TaxVision.Subscription.Application.Subscriptions;
using TaxVision.Subscription.Application.Subscriptions.Renewals;
using TaxVision.Subscription.Domain.Seats;
using TaxVision.Subscription.Domain.Subscriptions;
using TaxVision.Subscription.Domain.ValueObjects;
using TaxVision.Subscription.Infrastructure.Persistence;

namespace TaxVision.Subscription.Infrastructure.Scheduling;

/// <summary>Publica el intent de cobro por cada seat que llega a su NextRenewalAtUtc.
/// Completamente independiente de TenantSubscriptionRenewalJob — un seat puede renovarse
/// aunque la suscripción base no venza ese mismo día, y viceversa.</summary>
public sealed class SeatRenewalJob(
    IServiceScopeFactory scopeFactory,
    IDistributedLockFactory lockFactory,
    ILogger<SeatRenewalJob> logger
) : PeriodicSubscriptionJob(scopeFactory, lockFactory, logger, TimeSpan.FromHours(1), TimeSpan.FromMinutes(30))
{
    private const int BatchSize = 200;

    private const string BaseEndedReason = "Base subscription ended";

    protected override string JobName => "seat-renewal";

    protected override async Task RunOnceAsync(IServiceProvider services, CancellationToken ct)
    {
        var seats = services.GetRequiredService<ISubscriptionSeatRepository>();
        var logger = services.GetRequiredService<ILogger<SeatRenewalJob>>();

        var nowUtc = DateTime.UtcNow;
        var due = await seats.GetDueForRenewalAsync(nowUtc, BatchSize, ct);
        if (due.Count == 0)
            return;

        // El job es el origen de la traza: un id por pasada, para seguir junto todo lo que publique.
        var correlationId = Guid.NewGuid().ToString("N");
        await RenewAsync([.. due.Select(seat => (seat.Id, seat.TenantId))], nowUtc, correlationId, ct);
        logger.LogInformation("SeatRenewalJob processed {Count} due seat(s).", due.Count);
    }

    internal Task<JobBatchSummary> RenewAsync(
        IReadOnlyList<(Guid SeatId, Guid TenantId)> seats,
        DateTime nowUtc,
        string correlationId,
        CancellationToken ct
    ) => RunUnitsAsync(seats, (seat, unit, token) => RenewOneAsync(unit, seat, nowUtc, correlationId, token), ct);

    // La renovación en Processing y su SeatRenewalDue (el cobro) se confirman juntos o no se confirma nada.
    private static async Task<bool> RenewOneAsync(
        JobUnitContext<SubscriptionDbContext> unit,
        (Guid SeatId, Guid TenantId) item,
        DateTime nowUtc,
        string correlationId,
        CancellationToken ct
    )
    {
        unit.UseTenant(item.TenantId);
        var seat = await unit
            .Services.GetRequiredService<ISubscriptionSeatRepository>()
            .GetByIdAsync(item.SeatId, item.TenantId, ct);
        if (seat is null)
            return false;

        // C5 — mismo criterio que los add-ons. El tenant puede desactivar la pausa (seguir pagando
        // asientos con la base suspendida), pero con la base terminada el asiento se cancela igual.
        var subscription = await unit
            .Services.GetRequiredService<ISubscriptionRepository>()
            .GetByTenantIdAsync(item.TenantId, ct);
        if (subscription is not null)
        {
            var decision = ExtraBilling.Decide(subscription.Status);
            if (decision == ExtraBillingDecision.Cancel)
                return seat.CancelActive(BaseEndedReason, actorUserId: Guid.Empty, nowUtc).IsSuccess;

            if (decision == ExtraBillingDecision.Pause)
            {
                var settings = await unit
                    .Services.GetRequiredService<ISubscriptionTenantSettingsRepository>()
                    .GetByTenantIdAsync(item.TenantId, ct);
                if (settings is null || settings.PauseSeatRenewalsWhenBaseSuspended)
                    return false;
            }
        }

        // Un cambio de ciclo en curso o agendado lo aplica la base primero; el asiento renueva después.
        if (subscription?.HoldsExtraRenewals(seat.CurrentPeriodEndUtc!.Value) == true)
            return false;

        // Termina con el plan: lo renueva el job del plan en el mismo cobro.
        if (subscription is not null && RenewalBundle.Includes(subscription, seat))
            return false;

        var idempotencyKey = IdempotencyKeyFactory.SeatRenewal(seat.Id, seat.CurrentPeriodEndUtc!.Value);
        // PRC-01: un precio agendado para esta renovación entra antes de calcular el cobro.
        seat.ApplyScheduledPriceIfDue();
        // D-A: el período nuevo termina con el plan activo; el tramo se cobra a su precio y uno chico se regala.
        var planEndUtc = subscription is { Status: SubscriptionStatus.Active }
            ? subscription.CurrentPeriodEndUtc
            : (DateTime?)null;
        var next = SeatAlignment.ForRenewal(
            seat.UnitPrice,
            seat.BillingCycle,
            seat.CurrentPeriodEndUtc.Value,
            planEndUtc
        );
        if (next.AlignsWithoutCharge)
            return seat.AlignWithoutCharge(
                idempotencyKey,
                next.PeriodEndUtc,
                actorUserId: Guid.Empty,
                nowUtc
            ).IsSuccess;

        var result = seat.BeginRenewal(idempotencyKey, next.PeriodEndUtc, actorUserId: Guid.Empty, nowUtc);
        if (result.IsFailure)
        {
            unit.Services.GetRequiredService<ILogger<SeatRenewalJob>>()
                .LogWarning("Could not begin renewal for seat {SeatId}: {Code}.", seat.Id, result.Error.Code);
            return false;
        }

        var grossCents = (long)Math.Round(next.Price.Amount * 100m, MidpointRounding.AwayFromZero);
        // El descuento vigente que cubre asientos se mira con la fecha de inicio del período nuevo.
        var charge = subscription is null
            ? DiscountedCharge.Full(grossCents)
            : DiscountedCharge.For(
                subscription,
                DiscountChargeKind.Seats,
                grossCents,
                seat.UnitPrice.Currency,
                seat.CurrentPeriodEndUtc.Value
            );
        await unit.PublishAsync(
            new SeatRenewalDueIntegrationEvent
            {
                TenantId = seat.TenantId,
                CorrelationId = correlationId,
                SeatId = seat.Id,
                PeriodStartUtc = seat.CurrentPeriodEndUtc.Value,
                PeriodEndUtc = next.PeriodEndUtc,
                IdempotencyKey = idempotencyKey,
                AmountCents = charge.NetCents,
                Currency = seat.UnitPrice.Currency,
                DiscountAmountCents = charge.DiscountCents,
                DiscountSource = charge.Source,
                DiscountLabel = charge.Label,
                DiscountTerms = charge.Terms,
                // PRC-03: el recibo nombra el tipo de asiento y su ciclo.
                SeatType = seat.Type.ToString(),
                BillingCycle = RenewalBundle.CycleName(seat.BillingCycle),
            }
        );
        return true;
    }
}
