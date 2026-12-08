using BuildingBlocks.Domain;

namespace TaxVision.Mobile.Domain.Trips;

/// <summary>Cambio de la deducción de un viaje cerrado: antes, después, por qué y quién. Nunca se edita.</summary>
public sealed class TripDeductionChange : TenantEntity
{
    public const string PurposeChanged = "PurposeChanged";
    public const string RateRecalculated = "RateRecalculated";

    private TripDeductionChange() { }

    public Guid CustomerId { get; private set; }
    public Guid TripId { get; private set; }
    public string Cause { get; private set; } = string.Empty;
    public string PurposeBefore { get; private set; } = string.Empty;
    public string PurposeAfter { get; private set; } = string.Empty;
    public decimal? RateBefore { get; private set; }
    public decimal? RateAfter { get; private set; }
    public decimal? AmountBefore { get; private set; }
    public decimal? AmountAfter { get; private set; }
    public string? Reason { get; private set; }

    [UserReference(UserReferenceKind.Provenance, Note = "Operador que recalculó; vacío si lo cambió el cliente.")]
    public Guid? ChangedBy { get; private set; }
    public DateTime AtUtc { get; private set; }

    /// <summary>Se llama con el viaje ya cambiado; <paramref name="before"/> es lo que tenía.</summary>
    public static TripDeductionChange Record(
        Trip trip,
        string cause,
        string purposeBefore,
        TripDeduction before,
        string? reason,
        Guid? changedBy,
        DateTime atUtc
    )
    {
        var change = new TripDeductionChange
        {
            Id = Guid.NewGuid(),
            CustomerId = trip.CustomerId,
            TripId = trip.Id,
            Cause = cause,
            PurposeBefore = purposeBefore,
            PurposeAfter = trip.Purpose,
            RateBefore = before.RatePerMile,
            RateAfter = trip.DeductionRatePerMile,
            AmountBefore = before.Amount,
            AmountAfter = trip.DeductionAmount,
            Reason = reason,
            ChangedBy = changedBy,
            AtUtc = atUtc,
        };
        change.SetTenant(trip.TenantId);
        return change;
    }
}
