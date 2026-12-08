using TaxVision.Mobile.Domain.Trips;

namespace TaxVision.Mobile.Application.Trips;

/// <summary>Tarifa de reembolso de la oficina. <c>CanRemove</c>: empieza hoy o después.</summary>
public sealed record MileageRateResponse(
    Guid Id,
    string Purpose,
    DateOnly EffectiveFrom,
    decimal RatePerMile,
    string Currency,
    DateTime CreatedAt,
    Guid? CreatedBy,
    bool CanRemove
)
{
    public static MileageRateResponse From(MileageRate r, DateOnly officeToday) =>
        new(
            r.Id,
            r.Purpose,
            r.EffectiveFrom,
            r.RatePerMile,
            r.Currency,
            r.CreatedAtUtc,
            r.CreatedBy,
            r.CanRemove(officeToday)
        );
}
