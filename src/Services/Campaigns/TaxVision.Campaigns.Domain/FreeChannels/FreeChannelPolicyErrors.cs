using BuildingBlocks.Results;

namespace TaxVision.Campaigns.Domain.FreeChannels;

/// <summary>Errores de la política de plataforma de Push e In-App (<see cref="FreeChannelPolicy"/>).</summary>
public static class FreeChannelPolicyErrors
{
    public static readonly Error ReasonRequired = new(
        "FreeChannelPolicy.ReasonRequired",
        "A reason is required to change the policy."
    );
    public static readonly Error ReasonTooLong = new(
        "FreeChannelPolicy.ReasonTooLong",
        "The reason exceeds the maximum length."
    );
    public static readonly Error ActorRequired = new(
        "FreeChannelPolicy.ActorRequired",
        "The platform admin who changes the policy is required."
    );
    public static readonly Error NoChange = new("FreeChannelPolicy.NoChange", "The policy already has these values.");

    public static readonly Error FrequencyCapOutOfRange = new Error(
        "FreeChannelPolicy.FrequencyCapOutOfRange",
        "Per day must be 1-10 and per 7 days between the daily cap and 50."
    ).WithParams(
        ("minPerDay", 1),
        ("maxPerDay", FrequencyCap.MaxPerDay),
        ("maxPerSevenDays", FrequencyCap.MaxPerSevenDays)
    );

    public static readonly Error QuietHoursOutOfRange = new Error(
        "FreeChannelPolicy.QuietHoursOutOfRange",
        "Quiet hours must last between 1 and 14 hours, on whole minutes."
    ).WithParams(
        ("minHours", QuietHoursWindow.MinDuration.TotalHours),
        ("maxHours", QuietHoursWindow.MaxDuration.TotalHours)
    );

    public static readonly Error MinimumRecurrenceOutOfRange = new Error(
        "FreeChannelPolicy.MinimumRecurrenceOutOfRange",
        "The minimum recurrence must be between 1 and 168 hours."
    ).WithParams(("minHours", MinimumRecurrence.MinHours), ("maxHours", MinimumRecurrence.MaxHours));

    public static readonly Error DeviceFreshnessOutOfRange = new Error(
        "FreeChannelPolicy.DeviceFreshnessOutOfRange",
        "Device freshness must be between 1 and 90 days."
    ).WithParams(("minDays", DeviceFreshness.MinDays), ("maxDays", DeviceFreshness.MaxDays));
}
