using BuildingBlocks.Domain;
using BuildingBlocks.Results;

namespace TaxVision.Mobile.Domain.Trips;

/// <summary>
/// Tarifa con que la oficina reembolsa millas. No es la deducción del IRS y puede ser mayor o menor que ella.
/// </summary>
public sealed class MileageRate : TenantEntity
{
    private MileageRate() { }

    public string Purpose { get; private set; } = string.Empty;
    public DateOnly EffectiveFrom { get; private set; }
    public decimal RatePerMile { get; private set; }
    public string Currency { get; private set; } = string.Empty;
    public DateTime CreatedAtUtc { get; private set; }

    [UserReference(UserReferenceKind.Provenance, Note = "Quien creó la tarifa; vacío en las anteriores a guardarlo.")]
    public Guid? CreatedBy { get; private set; }
    public DateTime? RemovedAtUtc { get; private set; }

    [UserReference(UserReferenceKind.Provenance, Note = "Quien quitó la tarifa.")]
    public Guid? RemovedBy { get; private set; }

    public static Result<MileageRate> Create(
        Guid tenant,
        string purpose,
        DateOnly effectiveFrom,
        decimal rate,
        string? currency,
        Guid createdBy,
        DateOnly officeToday,
        DateTime nowUtc
    )
    {
        if (
            tenant == Guid.Empty
            || createdBy == Guid.Empty
            || !TripPurpose.IsDeductible(purpose)
            || effectiveFrom < new DateOnly(1970, 1, 1)
            || effectiveFrom < officeToday
            || rate < 0
            || rate > 1000
            || decimal.Round(rate, 4) != rate
            || currency is null
            || currency.Length != 3
        )
            return Result.Failure<MileageRate>(TripErrors.InvalidRate);
        foreach (var letter in currency)
            if (letter is < 'A' or > 'Z')
                return Result.Failure<MileageRate>(TripErrors.InvalidRate);
        var value = new MileageRate
        {
            Id = Guid.NewGuid(),
            Purpose = purpose,
            EffectiveFrom = effectiveFrom,
            RatePerMile = rate,
            Currency = currency,
            CreatedAtUtc = nowUtc,
            CreatedBy = createdBy,
        };
        value.SetTenant(tenant);
        return Result.Success(value);
    }

    /// <summary>Solo se quita una que empieza hoy o después: las anteriores ya pagaron viajes.</summary>
    public bool CanRemove(DateOnly officeToday) => RemovedAtUtc is null && EffectiveFrom >= officeToday;

    public Result Remove(Guid removedBy, DateOnly officeToday, DateTime nowUtc)
    {
        if (removedBy == Guid.Empty || !CanRemove(officeToday))
            return Result.Failure(TripErrors.RateInForce);
        RemovedAtUtc = nowUtc;
        RemovedBy = removedBy;
        return Result.Success();
    }
}
