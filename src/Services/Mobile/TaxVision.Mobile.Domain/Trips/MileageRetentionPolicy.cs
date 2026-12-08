using BuildingBlocks.Domain;
using BuildingBlocks.Results;

namespace TaxVision.Mobile.Domain.Trips;

/// <summary>
/// Plazo por oficina para conservar el recorrido GPS. Sin plazo configurado (sin fila o null) rige
/// <see cref="DefaultRetentionDays"/>: el recorrido nunca queda para siempre. Nunca baja del mínimo de la plataforma
/// (<see cref="MileagePolicy"/>): es evidencia fiscal del cliente.
/// </summary>
public sealed class MileageRetentionPolicy : TenantEntity
{
    /// <summary>Siete años.</summary>
    public const int DefaultRetentionDays = 2557;

    /// <summary>Diez años.</summary>
    public const int MaxRetentionDays = 3653;

    private MileageRetentionPolicy() { }

    /// <summary>El plazo que se aplica: el de la oficina o el por defecto, nunca menos que el mínimo.</summary>
    public static int EffectiveDays(int? configuredDays, int minimumDays) =>
        Math.Max(configuredDays ?? DefaultRetentionDays, minimumDays);

    public int? RetentionDays { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    public static Result<MileageRetentionPolicy> Create(
        Guid tenantId,
        int? retentionDays,
        int minimumDays,
        DateTime nowUtc
    )
    {
        if (tenantId == Guid.Empty || !IsValidPeriod(retentionDays, minimumDays))
            return Result.Failure<MileageRetentionPolicy>(TripErrors.InvalidRetention);
        var policy = new MileageRetentionPolicy
        {
            Id = tenantId,
            RetentionDays = retentionDays,
            UpdatedAtUtc = nowUtc,
        };
        policy.SetTenant(tenantId);
        return Result.Success(policy);
    }

    public Result Update(int? retentionDays, int minimumDays, DateTime nowUtc)
    {
        if (!IsValidPeriod(retentionDays, minimumDays))
            return Result.Failure(TripErrors.InvalidRetention);
        RetentionDays = retentionDays;
        UpdatedAtUtc = nowUtc;
        return Result.Success();
    }

    // Vacío es válido: rige el plazo por defecto.
    private static bool IsValidPeriod(int? days, int minimumDays) =>
        days is null || (days >= minimumDays && days <= MaxRetentionDays);
}
