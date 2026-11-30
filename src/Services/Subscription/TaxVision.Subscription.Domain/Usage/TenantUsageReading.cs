using BuildingBlocks.Results;

namespace TaxVision.Subscription.Domain.Usage;

/// <summary>Una lectura del consumo publicada por el servicio dueño de la clave: totales del período, no deltas.</summary>
public sealed record TenantUsageReading
{
    public const int KeyMaxLength = 100;
    public const int PeriodKeyMaxLength = 32;

    public string Key { get; }
    public string PeriodKey { get; }
    public DateTime PeriodStartUtc { get; }
    public DateTime? PeriodEndUtc { get; }
    public long Used { get; }
    public long Reserved { get; }
    public long Sequence { get; }
    public DateTime MeasuredAtUtc { get; }

    private TenantUsageReading(
        string key,
        string periodKey,
        DateTime periodStartUtc,
        DateTime? periodEndUtc,
        long used,
        long reserved,
        long sequence,
        DateTime measuredAtUtc
    )
    {
        Key = key;
        PeriodKey = periodKey;
        PeriodStartUtc = periodStartUtc;
        PeriodEndUtc = periodEndUtc;
        Used = used;
        Reserved = reserved;
        Sequence = sequence;
        MeasuredAtUtc = measuredAtUtc;
    }

    public static Result<TenantUsageReading> Create(
        string? key,
        string? periodKey,
        DateTime periodStartUtc,
        DateTime? periodEndUtc,
        long used,
        long reserved,
        long sequence,
        DateTime measuredAtUtc
    )
    {
        if (string.IsNullOrWhiteSpace(key) || key.Trim().Length > KeyMaxLength)
            return Invalid("key");
        if (string.IsNullOrWhiteSpace(periodKey) || periodKey.Trim().Length > PeriodKeyMaxLength)
            return Invalid("periodKey");
        if (used < 0 || reserved < 0 || sequence < 0)
            return Invalid("counters");
        if (periodEndUtc is { } end && end <= periodStartUtc)
            return Invalid("periodEndUtc");

        return Result.Success(
            new TenantUsageReading(
                key.Trim(),
                periodKey.Trim(),
                periodStartUtc,
                periodEndUtc,
                used,
                reserved,
                sequence,
                measuredAtUtc
            )
        );
    }

    private static Result<TenantUsageReading> Invalid(string field) =>
        Result.Failure<TenantUsageReading>(
            new Error("TenantUsage.InvalidReading", "The usage reading is not valid.").WithParams(("field", field))
        );
}
