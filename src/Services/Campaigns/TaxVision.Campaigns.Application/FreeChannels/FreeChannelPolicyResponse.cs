using TaxVision.Campaigns.Domain.FreeChannels;

namespace TaxVision.Campaigns.Application.FreeChannels;

/// <summary>
/// <c>GET /campaigns/platform/free-channel-policy</c>. <see cref="MaxConcurrentRuns"/> es informativo: es una
/// constante técnica (PB2 la lleva a la foto de derechos). Sin cambios guardados, las fechas van vacías.
/// </summary>
public sealed record FreeChannelPolicyResponse(
    string Mode,
    int PushPerDay,
    int PushPerSevenDays,
    int InAppPerDay,
    int InAppPerSevenDays,
    string QuietHoursStart,
    string QuietHoursEnd,
    int MinimumRecurrenceHours,
    int DeviceFreshnessDays,
    bool InvalidTokenSignalEnabled,
    int MaxConcurrentRuns,
    DateTime? UpdatedAtUtc,
    Guid? UpdatedBy
)
{
    public static FreeChannelPolicyResponse From(FreeChannelPolicy policy, bool stored)
    {
        var limits = policy.Limits;
        return new(
            limits.Mode.ToString(),
            limits.PushCap.PerDay,
            limits.PushCap.PerSevenDays,
            limits.InAppCap.PerDay,
            limits.InAppCap.PerSevenDays,
            limits.PushQuietHours.Starts.ToString("HH:mm"),
            limits.PushQuietHours.Ends.ToString("HH:mm"),
            (int)limits.MinimumRecurrence.Interval.TotalHours,
            limits.DeviceFreshness.Days,
            limits.InvalidTokenSignalEnabled,
            FreeChannelConcurrency.MaxOpenRuns,
            stored ? policy.UpdatedAtUtc : null,
            stored ? policy.UpdatedBy : null
        );
    }
}

/// <summary>Un cambio del historial de la política.</summary>
public sealed record FreeChannelPolicyChangeItem(
    string Setting,
    string Before,
    string After,
    string Reason,
    Guid ChangedBy,
    DateTime AtUtc
);
