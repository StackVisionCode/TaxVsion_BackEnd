using BuildingBlocks.Results;
using TaxVision.Wallet.Domain.Pricing;

namespace TaxVision.Wallet.Domain.Reservations;

public static class ReservationErrors
{
    public static readonly Error TenantRequired = new("Reservation.Tenant", "TenantId is required.");
    public static readonly Error ReferenceRequired = new(
        "Reservation.Reference",
        "ReferenceType and ReferenceId are required."
    );
    public static readonly Error NotFound = new("Reservation.NotFound", "Reservation not found.");
    public static readonly Error AmountNotPositive = new(
        "Reservation.AmountNotPositive",
        "Reserved amount must be positive."
    );
    public static readonly Error AlreadySettled = new(
        "Reservation.AlreadySettled",
        "The reservation is already settled."
    );
    public static readonly Error Expired = new(
        "Reservation.Expired",
        "The reservation expired and its funds were released."
    );
    public static readonly Error NotSettledYet = new(
        "Reservation.NotSettledYet",
        "The reservation is not settled yet; nothing was charged to refund."
    );
    public static readonly Error NothingToRefund = new(
        "Reservation.NothingToRefund",
        "Nothing charged is left to refund on this reservation."
    );
    public static readonly Error SettlementMismatch = new(
        "Reservation.SettlementMismatch",
        "Consumed + released must equal the reserved amount."
    );

    /// <summary>CMP-022: Push no se cobra; reservar unidades de un canal gratuito es un error del productor.</summary>
    public static Error ChannelNotBillable(PriceChannel channel) =>
        new Error("Wallet.Channel.NotBillable", "This channel is free and cannot be charged.").WithParams(
            ("channel", channel.ToString())
        );

    /// <summary>Fondos insuficientes para reservar — lleva el faltante (micros) en el mensaje para el PEP.</summary>
    public static Error InsufficientFunds(long deficitMicros) =>
        new("Reservation.InsufficientFunds", $"Insufficient wallet balance; missing {deficitMicros} micros.");
}
