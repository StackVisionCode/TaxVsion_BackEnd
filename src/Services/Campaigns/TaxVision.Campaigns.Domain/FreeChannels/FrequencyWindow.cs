using BuildingBlocks.TimeZones;

namespace TaxVision.Campaigns.Domain.FreeChannels;

/// <summary>Días naturales de la oficina para el tope: desde la medianoche de hoy y desde la de hace 6 días.</summary>
public sealed record FrequencyWindow(DateTime TodayStartUtc, DateTime SevenDaysStartUtc)
{
    public static FrequencyWindow At(DateTime nowUtc, ResolvedTimeZone officeZone)
    {
        var today = CivilDate.Of(nowUtc, officeZone);
        return new FrequencyWindow(MidnightUtc(today, officeZone), MidnightUtc(today.AddDays(-6), officeZone));
    }

    private static DateTime MidnightUtc(DateOnly day, ResolvedTimeZone zone) =>
        WallTime.ToUtc(day, TimeOnly.MinValue, zone, NonexistentTimePolicy.ShiftForward).Value;
}
