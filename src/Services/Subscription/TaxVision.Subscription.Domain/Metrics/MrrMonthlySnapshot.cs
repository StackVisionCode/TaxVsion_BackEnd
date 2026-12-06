using BuildingBlocks.Domain;
using BuildingBlocks.Results;

namespace TaxVision.Subscription.Domain.Metrics;

/// <summary>El MRR de una oficina en la foto del mes.</summary>
public sealed class MrrMonthlySnapshotOffice : BaseEntity
{
    private MrrMonthlySnapshotOffice() { }

    internal MrrMonthlySnapshotOffice(Guid snapshotId, Guid tenantId, long mrrCents)
    {
        SnapshotId = snapshotId;
        TenantId = tenantId;
        MrrCents = mrrCents;
    }

    public Guid SnapshotId { get; private set; }
    public Guid TenantId { get; private set; }
    public long MrrCents { get; private set; }
}

/// <summary>
/// V2-F6-L09: foto del MRR contratado de un mes cerrado y una moneda, con los movimientos contra el mes anterior:
/// nuevo (oficina que no pagaba), expansión (sube), contracción (baja) y baja (dejó de pagar). Siempre cumple
/// MRR = MRR anterior + nuevo + expansión − contracción − baja. Inmutable: una por mes y moneda.
/// </summary>
public sealed class MrrMonthlySnapshot : TenantlessAggregateRoot
{
    public const int CurrencyMaxLength = 3;

    private readonly List<MrrMonthlySnapshotOffice> _offices = [];

    private MrrMonthlySnapshot() { }

    /// <summary>Primer día del mes (UTC) que la foto cierra.</summary>
    public DateTime MonthStartUtc { get; private set; }
    public string Currency { get; private set; } = default!;
    public long MrrCents { get; private set; }
    public int PayingOffices { get; private set; }
    public long NewCents { get; private set; }
    public long ExpansionCents { get; private set; }
    public long ContractionCents { get; private set; }
    public long ChurnCents { get; private set; }
    public DateTime TakenAtUtc { get; private set; }

    public IReadOnlyCollection<MrrMonthlySnapshotOffice> Offices => _offices;

    public long ArrCents => MrrCents * 12;

    /// <param name="offices">MRR por oficina de este mes (solo las que pagan).</param>
    /// <param name="previous">MRR por oficina del mes anterior; null si no hay foto anterior.</param>
    public static Result<MrrMonthlySnapshot> Take(
        DateTime monthStartUtc,
        string currency,
        IReadOnlyDictionary<Guid, long> offices,
        IReadOnlyDictionary<Guid, long>? previous,
        DateTime nowUtc
    )
    {
        if (
            monthStartUtc.Kind != DateTimeKind.Utc
            || monthStartUtc.Day != 1
            || monthStartUtc.TimeOfDay != TimeSpan.Zero
        )
            return Result.Failure<MrrMonthlySnapshot>(
                new Error("MrrSnapshot.InvalidMonth", "The month must start on day 1 at 00:00 UTC.")
            );
        if (string.IsNullOrWhiteSpace(currency) || currency.Trim().Length != CurrencyMaxLength)
            return Result.Failure<MrrMonthlySnapshot>(
                new Error("MrrSnapshot.InvalidCurrency", "The currency must be a 3-letter code.")
            );

        var paying = offices.Where(pair => pair.Value > 0).ToDictionary(pair => pair.Key, pair => pair.Value);
        var before = previous?.Where(pair => pair.Value > 0).ToDictionary(pair => pair.Key, pair => pair.Value) ?? [];

        var snapshot = new MrrMonthlySnapshot
        {
            MonthStartUtc = monthStartUtc,
            Currency = currency.Trim().ToUpperInvariant(),
            MrrCents = paying.Values.Sum(),
            PayingOffices = paying.Count,
            TakenAtUtc = nowUtc,
        };

        foreach (var (tenantId, cents) in paying)
        {
            snapshot._offices.Add(new MrrMonthlySnapshotOffice(snapshot.Id, tenantId, cents));
            if (!before.TryGetValue(tenantId, out var last))
                snapshot.NewCents += cents;
            else if (cents > last)
                snapshot.ExpansionCents += cents - last;
            else if (cents < last)
                snapshot.ContractionCents += last - cents;
        }

        snapshot.ChurnCents = before.Where(pair => !paying.ContainsKey(pair.Key)).Sum(pair => pair.Value);
        return Result.Success(snapshot);
    }

    public IReadOnlyDictionary<Guid, long> OfficeValues() =>
        _offices.ToDictionary(office => office.TenantId, office => office.MrrCents);
}
