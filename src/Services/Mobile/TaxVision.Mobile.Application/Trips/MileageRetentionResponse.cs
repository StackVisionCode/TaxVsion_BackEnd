using TaxVision.Mobile.Domain.Trips;

namespace TaxVision.Mobile.Application.Trips;

/// <summary>Plazo del recorrido GPS de la oficina, con el mínimo de la plataforma y el máximo que acepta.</summary>
public sealed record MileageRetentionResponse(
    int? RetentionDays,
    bool Configured,
    int EffectiveRetentionDays,
    int MinimumRetentionDays,
    int MaximumRetentionDays
)
{
    public static MileageRetentionResponse From(int? configuredDays, int minimumDays) =>
        new(
            configuredDays,
            configuredDays is not null,
            MileageRetentionPolicy.EffectiveDays(configuredDays, minimumDays),
            minimumDays,
            MileageRetentionPolicy.MaxRetentionDays
        );
}
