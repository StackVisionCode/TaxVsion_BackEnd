using TaxVision.Campaigns.Domain.FreeChannels;

namespace TaxVision.Campaigns.Api.Requests;

/// <summary>
/// PlatformAdmin cambia la política de Push e In-App. <c>Reason</c> obligatorio; los campos que no vienen se quedan
/// como están. Horas en formato <c>HH:mm</c> (zona de cada oficina). <c>PushEnabled</c>/<c>InAppEnabled</c> encienden
/// o apagan el canal en toda la plataforma.
/// </summary>
public sealed record ChangeFreeChannelPolicyRequest(
    string? Reason,
    FreeChannelsMode? Mode = null,
    int? PushPerDay = null,
    int? PushPerSevenDays = null,
    int? InAppPerDay = null,
    int? InAppPerSevenDays = null,
    string? QuietHoursStart = null,
    string? QuietHoursEnd = null,
    int? MinimumRecurrenceHours = null,
    int? DeviceFreshnessDays = null,
    bool? InvalidTokenSignalEnabled = null,
    bool? PushEnabled = null,
    bool? InAppEnabled = null
);
