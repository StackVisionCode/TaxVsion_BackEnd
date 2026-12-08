using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using TaxVision.Mobile.Domain.Trips;

namespace TaxVision.Mobile.Application.Platform.MileageRates;

/// <summary>Una versión del catálogo del IRS para la consola. <c>Status</c>: Published, Superseded o Withdrawn.</summary>
public sealed record StandardRateItem(
    Guid Id,
    string Purpose,
    decimal RatePerMile,
    string Currency,
    DateOnly EffectiveFrom,
    DateOnly EffectiveTo,
    int Version,
    string Status,
    string Source,
    string? SourceUrl,
    string? Reason,
    DateTime CreatedAtUtc,
    Guid? CreatedBy,
    string? ClosedReason,
    DateTime? ClosedAtUtc,
    Guid? ClosedBy
)
{
    public static IReadOnlyList<StandardRateItem> From(
        IReadOnlyList<StandardMileageRate> rates,
        IReadOnlyList<StandardMileageRate> catalog
    ) => rates.Select(r => From(r, catalog)).ToArray();

    public static StandardRateItem From(StandardMileageRate r, IReadOnlyList<StandardMileageRate> catalog) =>
        new(
            r.Id,
            r.Purpose,
            r.RatePerMile,
            r.Currency,
            r.EffectiveFrom,
            new StandardRateBook(catalog, TimeZoneInfo.Utc).EffectiveTo(r),
            r.Version,
            r.Status.ToString(),
            r.Source,
            r.SourceUrl,
            r.Reason,
            r.CreatedAtUtc,
            r.CreatedBy,
            r.ClosedReason,
            r.ClosedAtUtc,
            r.ClosedBy
        );
}

/// <summary>Operador que hace un cambio, con su sello para la auditoría.</summary>
public sealed record MileageOperator(Guid UserId, PlatformOperatorStamp? Stamp);
