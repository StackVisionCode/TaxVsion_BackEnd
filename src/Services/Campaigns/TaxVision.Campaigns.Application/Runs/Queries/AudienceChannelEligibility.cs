namespace TaxVision.Campaigns.Application.Runs.Queries;

/// <summary>
/// Fila del panel «Who will receive it»: unidades del canal, las que saldrían y las excluidas por motivo (las de
/// Campaigns y las de Notification). <see cref="EligibilityChecked"/> = falso si Notification no respondió y los
/// motivos de Push/In-App no están. PB2 (solo Push/In-App): <see cref="QuotaRemaining"/> y <see cref="QuotaLimit"/> de la
/// cuota del mes; <see cref="QuotaExceeded"/> = los elegibles no caben y los límites se aplican (<c>quota_exceeded</c>).
/// </summary>
public sealed record AudienceChannelEligibility(
    string Channel,
    int Selected,
    int Eligible,
    int Excluded,
    IReadOnlyList<AudienceExclusionCount> Reasons,
    bool EligibilityChecked,
    bool QuotaExceeded = false,
    long? QuotaRemaining = null,
    long? QuotaLimit = null
);
