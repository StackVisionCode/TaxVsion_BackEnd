using BuildingBlocks.Domain;
using TaxVision.Subscription.Domain.Pricing;
using TaxVision.Subscription.Domain.ValueObjects;

namespace TaxVision.Subscription.Domain.Seats;

/// <summary>
/// PRC-01: una edición de precio de un tipo de asiento (mensual y anual). Inmutable; las compras guardan su Id y un
/// precio nuevo abre otra. Entidad hija de <see cref="SeatPricing"/> (Id del dominio: <c>ValueGeneratedNever()</c>).
/// </summary>
public sealed class SeatPriceEdition : BaseEntity, IPriceEdition
{
    private SeatPriceEdition() { }

    public Guid SeatPricingId { get; private set; }
    public SeatType SeatType { get; private set; }
    public int Version { get; private set; }
    public Money Monthly { get; private set; } = null!;
    public Money Yearly { get; private set; } = null!;
    public DateTime EffectiveFromUtc { get; private set; }
    public string? Reason { get; private set; }

    [UserReference(UserReferenceKind.Provenance)]
    public Guid CreatedBy { get; private set; }

    internal static SeatPriceEdition Open(
        Guid seatPricingId,
        SeatType seatType,
        int version,
        Money monthly,
        Money yearly,
        string? reason,
        Guid actorUserId,
        DateTime nowUtc
    ) =>
        new()
        {
            SeatPricingId = seatPricingId,
            SeatType = seatType,
            Version = version,
            // Copias propias: Money es owned type y EF no comparte una instancia entre filas.
            Monthly = Money.Create(monthly.Amount, monthly.Currency).Value,
            Yearly = Money.Create(yearly.Amount, yearly.Currency).Value,
            EffectiveFromUtc = nowUtc,
            Reason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim(),
            CreatedBy = actorUserId,
        };

    /// <summary>El asiento no tiene tramos por cantidad: el precio es el mismo para cualquier cantidad.</summary>
    public ContractedPrice ContractedPriceFor(int quantity) => new(Id, Monthly, Yearly);
}
