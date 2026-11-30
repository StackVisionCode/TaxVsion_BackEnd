using System.Globalization;
using BuildingBlocks.TimeZones;

namespace BuildingBlocks.Quotas;

/// <summary>
/// Período de una cuota. Mensual: empieza el día del ancla (inicio del período de la suscripción) a medianoche de la
/// oficina; día 29–31 → último día del mes corto; sin ancla, el mes UTC. <see cref="Key"/> es la fecha de inicio
/// (<c>yyyy-MM-dd</c>, local con ancla, UTC sin ancla). Capacidad y concurrencia usan <see cref="Ongoing"/>.
/// Los vectores comunes con Node están en <c>deploy/tests/Shared/usage-period-vectors.json</c>.
/// </summary>
public sealed record UsagePeriod
{
    public const string OngoingKey = "ongoing";

    /// <summary>Sin período: lo que existe ahora (buzones conectados, llamadas abiertas).</summary>
    public static UsagePeriod Ongoing { get; } = new(OngoingKey, DateTime.UnixEpoch, null);

    public string Key { get; }
    public DateTime StartUtc { get; }

    /// <summary>Inicio del período siguiente (exclusivo); null en <see cref="Ongoing"/>.</summary>
    public DateTime? EndUtc { get; }

    private UsagePeriod(string key, DateTime startUtc, DateTime? endUtc)
    {
        Key = key;
        StartUtc = startUtc;
        EndUtc = endUtc;
    }

    /// <summary>Período mensual vigente en <paramref name="nowUtc"/>. Una zona desconocida cuenta como UTC.</summary>
    public static UsagePeriod MonthOf(DateTime nowUtc, DateTime? anchorUtc, string? timeZoneId) =>
        MonthOf(nowUtc, anchorUtc, ResolvedTimeZone.Resolve(timeZoneId));

    public static UsagePeriod MonthOf(DateTime nowUtc, DateTime? anchorUtc, ResolvedTimeZone zone)
    {
        if (anchorUtc is not { } anchor)
            return CalendarMonthUtc(nowUtc);

        var anchorDay = CivilDate.Of(anchor, zone).Day;
        var startUtc = MonthlyUsagePeriod.StartUtc(nowUtc, anchor, zone);
        var startDate = CivilDate.Of(startUtc, zone);
        var next = startDate.AddMonths(1);
        var endDate = new DateOnly(
            next.Year,
            next.Month,
            Math.Min(anchorDay, DateTime.DaysInMonth(next.Year, next.Month))
        );
        return new UsagePeriod(Format(startDate), startUtc, LocalDay.StartUtc(endDate, zone));
    }

    public bool Contains(DateTime instantUtc) => instantUtc >= StartUtc && (EndUtc is not { } end || instantUtc < end);

    private static UsagePeriod CalendarMonthUtc(DateTime nowUtc)
    {
        var start = new DateTime(nowUtc.Year, nowUtc.Month, 1, 0, 0, 0, DateTimeKind.Utc);
        return new UsagePeriod(Format(DateOnly.FromDateTime(start)), start, start.AddMonths(1));
    }

    private static string Format(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
