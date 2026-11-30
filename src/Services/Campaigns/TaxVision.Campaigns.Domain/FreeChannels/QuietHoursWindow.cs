using BuildingBlocks.Results;
using BuildingBlocks.TimeZones;

namespace TaxVision.Campaigns.Domain.FreeChannels;

/// <summary>
/// CMP-017: franja sin Push de campaña en la zona de la oficina (los clientes no traen zona). Puede cruzar la
/// medianoche. In-App no interrumpe y no tiene horas silenciosas.
/// </summary>
public sealed record QuietHoursWindow
{
    public static readonly TimeSpan MinDuration = TimeSpan.FromHours(1);
    public static readonly TimeSpan MaxDuration = TimeSpan.FromHours(14);

    private QuietHoursWindow(TimeOnly starts, TimeOnly ends)
    {
        Starts = starts;
        Ends = ends;
    }

    public TimeOnly Starts { get; }
    public TimeOnly Ends { get; }

    public static QuietHoursWindow Default { get; } = new(new TimeOnly(21, 0), new TimeOnly(8, 0));

    public static Result<QuietHoursWindow> Create(TimeOnly starts, TimeOnly ends)
    {
        var duration = starts < ends ? ends - starts : TimeSpan.FromDays(1) - (starts - ends);
        var wholeMinutes = starts.Second == 0 && ends.Second == 0 && starts.Millisecond == 0 && ends.Millisecond == 0;
        return wholeMinutes && duration >= MinDuration && duration <= MaxDuration
            ? Result.Success(new QuietHoursWindow(starts, ends))
            : Result.Failure<QuietHoursWindow>(FreeChannelPolicyErrors.QuietHoursOutOfRange);
    }

    /// <summary>Null si <paramref name="atUtc"/> cae fuera de la franja; si no, el instante en que termina.</summary>
    public DateTime? NextOpening(DateTime atUtc, ResolvedTimeZone officeZone)
    {
        var local = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(atUtc, DateTimeKind.Utc), officeZone.Zone);
        var time = TimeOnly.FromDateTime(local);
        var crossesMidnight = Starts > Ends;
        var inside = crossesMidnight ? time >= Starts || time < Ends : time >= Starts && time < Ends;
        if (!inside)
            return null;

        var day = DateOnly.FromDateTime(local);
        var openingDay = crossesMidnight && time >= Starts ? day.AddDays(1) : day;
        return WallTime.ToUtc(openingDay, Ends, officeZone, NonexistentTimePolicy.ShiftForward).Value;
    }

    public override string ToString() => $"{Starts:HH\\:mm}-{Ends:HH\\:mm}";
}
