using BuildingBlocks.Messaging.PaymentAppIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Application.Common;
using TaxVision.Subscription.Application.Subscriptions.Renewals;
using TaxVision.Subscription.Domain.AddOns;
using TaxVision.Subscription.Domain.Seats;
using TaxVision.Subscription.Domain.Subscriptions;
using TaxVision.Subscription.Domain.ValueObjects;

namespace TaxVision.Subscription.Application.Seats.Commands.StartSeatCheckout;

/// <summary>Paso 1 de SUB-7: confirma la intención antes de llamar a PaymentApp.</summary>
public sealed record ReserveSeatCheckoutCommand(StartSeatCheckoutCommand Request)
{
    public Guid TenantId => Request.TenantId;
}

/// <summary><paramref name="OpenCheckout"/> viene si ya hay una sesión viva de esa compra: no se llama a PaymentApp.</summary>
public sealed record SeatCheckoutReservation(
    Guid IntentId,
    long TotalCents,
    string Currency,
    int Quantity,
    StartSeatCheckoutResponse? OpenCheckout = null,
    long? DiscountCents = null,
    string? DiscountSource = null,
    string? DiscountLabel = null,
    // Checkout de otro proveedor que se canceló para abrir este; el inicio cierra su sesión.
    Guid? ReplacedPaymentId = null,
    Guid? ReplacedIntentId = null,
    // PRC-03: la línea del recibo, con el tipo de asiento, el ciclo y hasta cuándo cubre el prorrateo.
    IReadOnlyList<SaaSChargeLine>? Lines = null,
    // El descuento como datos, para el recibo en el idioma de la oficina.
    BuildingBlocks.Contracts.Discounts.ChargeDiscountTerms? DiscountTerms = null
);

public static class ReserveSeatCheckoutHandler
{
    private static readonly SubscriptionStatus[] PurchasableStatuses =
    [
        SubscriptionStatus.Trialing,
        SubscriptionStatus.Active,
    ];

    public static async Task<Result<SeatCheckoutReservation>> Handle(
        ReserveSeatCheckoutCommand reservation,
        ISubscriptionRepository subscriptions,
        ISeatPricingRepository seatPricing,
        ISeatPurchaseIntentRepository intents,
        IUnitOfWork unitOfWork,
        CancellationToken ct
    )
    {
        var replaced = await ReplaceOtherProviderAsync(reservation, intents, unitOfWork, ct);
        var reserved = await ReserveAsync(reservation, subscriptions, seatPricing, intents, unitOfWork, ct);
        return replaced is null || reserved.IsFailure
            ? reserved
            : Result.Success(
                reserved.Value with
                {
                    ReplacedPaymentId = replaced.PaymentId,
                    ReplacedIntentId = replaced.IntentId,
                }
            );
    }

    // Un checkout abierto con otro proveedor se cancela (y se guarda) antes de reservar el nuevo.
    private static async Task<ReplacedCheckout?> ReplaceOtherProviderAsync(
        ReserveSeatCheckoutCommand reservation,
        ISeatPurchaseIntentRepository intents,
        IUnitOfWork unitOfWork,
        CancellationToken ct
    )
    {
        var nowUtc = DateTime.UtcNow;
        var open = await intents.GetOpenByTenantAsync(reservation.Request.TenantId, nowUtc, ct);
        if (open is null || !open.IsOpen(nowUtc) || open.OpenedWith(reservation.Request.Provider))
            return null;

        open.Cancel(reservation.Request.RequestedByUserId, nowUtc, CheckoutProviderSwitch.Reason);
        await unitOfWork.SaveChangesAsync(ct);
        return open.SaaSPaymentId is { } paymentId ? new ReplacedCheckout(open.Id, paymentId) : null;
    }

    private static async Task<Result<SeatCheckoutReservation>> ReserveAsync(
        ReserveSeatCheckoutCommand reservation,
        ISubscriptionRepository subscriptions,
        ISeatPricingRepository seatPricing,
        ISeatPurchaseIntentRepository intents,
        IUnitOfWork unitOfWork,
        CancellationToken ct
    )
    {
        var command = reservation.Request;
        var reused = await ReuseOpenCheckoutAsync(command, intents, ct);
        if (reused is not null)
            return reused;

        var prepared = await PrepareIntentAsync(command, subscriptions, seatPricing, ct);
        if (prepared.IsFailure)
            return Result.Failure<SeatCheckoutReservation>(prepared.Error);

        var (intent, charge, periodEndUtc) = prepared.Value;
        var unattached = await intents.GetUnattachedByTenantAsync(command.TenantId, ct);
        if (unattached is not null && IsSameRequest(command, unattached))
            return Reserved(unattached, charge, periodEndUtc);

        await intents.AddAsync(intent, ct);
        await unitOfWork.SaveChangesAsync(ct);

        return Result.Success(
            new SeatCheckoutReservation(
                intent.Id,
                intent.ProratedTotal.Cents,
                intent.ProratedTotal.Currency,
                intent.Quantity,
                DiscountCents: charge.DiscountCents,
                DiscountSource: charge.Source,
                DiscountLabel: charge.Label,
                DiscountTerms: charge.Terms,
                Lines: [LineOf(intent, charge, periodEndUtc)]
            )
        );
    }

    // El intent guarda el neto; el descuento se toma del cobro recién calculado si ese neto coincide.
    private static Result<SeatCheckoutReservation> Reserved(
        SeatPurchaseIntent intent,
        DiscountedCharge charge,
        DateTime periodEndUtc
    )
    {
        var same = charge.NetCents == intent.ProratedTotal.Cents;
        return Result.Success(
            new SeatCheckoutReservation(
                intent.Id,
                intent.ProratedTotal.Cents,
                intent.ProratedTotal.Currency,
                intent.Quantity,
                DiscountCents: same ? charge.DiscountCents : null,
                DiscountSource: same ? charge.Source : null,
                DiscountLabel: same ? charge.Label : null,
                DiscountTerms: same ? charge.Terms : null,
                Lines: [LineOf(intent, same ? charge : null, periodEndUtc)]
            )
        );
    }

    // Desde que se calculó el prorrateo hasta el fin del período del plan, con el que co-terminan los asientos.
    private static SaaSChargeLine LineOf(SeatPurchaseIntent intent, DiscountedCharge? charge, DateTime periodEndUtc) =>
        PurchaseChargeLine.For(
            RenewalBundle.SeatTarget,
            RenewalBundle.SeatLabel(intent.SeatType),
            intent.SeatType.ToString(),
            intent.Quantity,
            charge?.GrossCents ?? intent.ProratedTotal.Cents,
            charge?.DiscountCents,
            intent.BillingCycle,
            intent.CreatedAtUtc,
            periodEndUtc
        );

    private static bool IsSameRequest(StartSeatCheckoutCommand command, SeatPurchaseIntent intent) =>
        Enum.TryParse<SeatType>(command.SeatType, ignoreCase: true, out var seatType)
        && intent.Matches(seatType, command.Quantity, intent.BillingCycle, command.AutoRenew);

    /// <summary>
    /// Guard del doble cobro: mientras la sesión de checkout anterior siga viva, la misma compra devuelve esa
    /// misma URL en vez de abrir un segundo cobro (doble clic, reintento tras un corte, volver atrás). Si lo que
    /// se pide es distinto, se rechaza: dos sesiones pagables a la vez es justo lo que hay que evitar.
    /// </summary>
    private static async Task<Result<SeatCheckoutReservation>?> ReuseOpenCheckoutAsync(
        StartSeatCheckoutCommand command,
        ISeatPurchaseIntentRepository intents,
        CancellationToken ct
    )
    {
        var nowUtc = DateTime.UtcNow;
        var open = await intents.GetOpenByTenantAsync(command.TenantId, nowUtc, ct);
        if (open is null || !open.IsOpen(nowUtc))
            return null;

        if (!IsSameRequest(command, open))
            return Result.Failure<SeatCheckoutReservation>(
                new Error(
                    "Seat.CheckoutInProgress",
                    "There is already a seat purchase waiting for payment. Finish it or wait for it to expire."
                )
            );

        return Result.Success(
            new SeatCheckoutReservation(
                open.Id,
                open.ProratedTotal.Cents,
                open.ProratedTotal.Currency,
                open.Quantity,
                new StartSeatCheckoutResponse(
                    open.Id,
                    open.CheckoutUrl!,
                    open.SaaSPaymentId!.Value,
                    open.CheckoutExpiresAtUtc!.Value
                )
            )
        );
    }

    private static async Task<
        Result<(SeatPurchaseIntent Intent, DiscountedCharge Charge, DateTime PeriodEndUtc)>
    > PrepareIntentAsync(
        StartSeatCheckoutCommand command,
        ISubscriptionRepository subscriptions,
        ISeatPricingRepository seatPricing,
        CancellationToken ct
    )
    {
        if (command.Quantity is < 1 or > 500)
            return Result.Failure<(SeatPurchaseIntent, DiscountedCharge, DateTime)>(
                new Error("Seat.InvalidQuantity", "Quantity must be between 1 and 500.")
            );

        if (!Enum.TryParse<SeatType>(command.SeatType, ignoreCase: true, out var seatType))
            return Result.Failure<(SeatPurchaseIntent, DiscountedCharge, DateTime)>(
                new Error("Seat.InvalidType", "Unknown seat type.")
            );
        if (SeatPurchasePolicy.EnsureSold(seatType) is { IsFailure: true } notSold)
            return Result.Failure<(SeatPurchaseIntent, DiscountedCharge, DateTime)>(notSold.Error);

        var subscription = await subscriptions.GetByTenantIdAsync(command.TenantId, ct);
        if (subscription is null)
            return Result.Failure<(SeatPurchaseIntent, DiscountedCharge, DateTime)>(
                new Error("Subscription.NotFound", "Subscription does not exist.")
            );

        if (Array.IndexOf(PurchasableStatuses, subscription.Status) < 0)
            return Result.Failure<(SeatPurchaseIntent, DiscountedCharge, DateTime)>(
                new Error(
                    "Subscription.CannotPurchaseSeats",
                    $"Cannot purchase seats while subscription is {subscription.Status}."
                )
            );

        var pricing = await seatPricing.GetAsync(ct);
        if (pricing is null)
            return Result.Failure<(SeatPurchaseIntent, DiscountedCharge, DateTime)>(
                new Error("SeatPricing.NotFound", "Seat pricing catalog does not exist.")
            );

        var unitPrice = pricing.ResolveUnitPrice(seatType, subscription.BillingCycle);
        if (unitPrice.IsFailure)
            return Result.Failure<(SeatPurchaseIntent, DiscountedCharge, DateTime)>(unitPrice.Error);

        var prorated = ProrationCalculator.InitialPeriod(
            unitPrice.Value,
            subscription.CurrentPeriodStartUtc,
            subscription.CurrentPeriodEndUtc,
            DateTime.UtcNow
        );
        if (prorated.IsFailure)
            return Result.Failure<(SeatPurchaseIntent, DiscountedCharge, DateTime)>(prorated.Error);

        var proratedUnitCents = (long)Math.Round(prorated.Value.Amount * 100m, MidpointRounding.AwayFromZero);
        var totalCents = proratedUnitCents * command.Quantity;
        if (totalCents <= 0)
            return Result.Failure<(SeatPurchaseIntent, DiscountedCharge, DateTime)>(
                new Error(
                    "Seats.Checkout.NothingToCharge",
                    "This seat type is free; use the direct purchase instead of checkout."
                )
            );

        // Si el descuento vigente cubre asientos, el prorrateo sale con descuento.
        var charge = DiscountedCharge.For(
            subscription,
            DiscountChargeKind.Seats,
            totalCents,
            unitPrice.Value.Currency,
            DateTime.UtcNow
        );
        var intent = SeatPurchaseIntent.Create(
            command.TenantId,
            seatType,
            command.Quantity,
            command.AutoRenew,
            unitPrice.Value,
            subscription.BillingCycle,
            Money.FromCents(charge.NetCents, unitPrice.Value.Currency),
            command.RequestedByUserId,
            DateTime.UtcNow
        );
        return intent.IsFailure
            ? Result.Failure<(SeatPurchaseIntent, DiscountedCharge, DateTime)>(intent.Error)
            : Result.Success((intent.Value, charge, subscription.CurrentPeriodEndUtc));
    }
}
