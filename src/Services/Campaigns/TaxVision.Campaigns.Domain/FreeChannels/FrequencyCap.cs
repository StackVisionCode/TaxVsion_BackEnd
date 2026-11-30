using BuildingBlocks.Results;

namespace TaxVision.Campaigns.Domain.FreeChannels;

/// <summary>
/// CMP-016: tope por cliente y canal (por día y en 7 días naturales de la oficina). Protege al cliente: no se amplía
/// por oficina. Sobre el tope la unidad se omite (<c>Skipped(frequency_cap)</c>), no se retiene.
/// </summary>
public sealed record FrequencyCap
{
    public const int MaxPerDay = 10;
    public const int MaxPerSevenDays = 50;

    private FrequencyCap(int perDay, int perSevenDays)
    {
        PerDay = perDay;
        PerSevenDays = perSevenDays;
    }

    public int PerDay { get; }
    public int PerSevenDays { get; }

    public static FrequencyCap PushDefault { get; } = new(1, 3);
    public static FrequencyCap InAppDefault { get; } = new(2, 7);

    /// <summary>Nunca 0 ni negativo; en 7 días al menos lo de un día y como mucho 7 días llenos.</summary>
    public static Result<FrequencyCap> Create(int perDay, int perSevenDays) =>
        perDay is < 1 or > MaxPerDay || perSevenDays < perDay || perSevenDays > Math.Min(MaxPerSevenDays, perDay * 7)
            ? Result.Failure<FrequencyCap>(FreeChannelPolicyErrors.FrequencyCapOutOfRange)
            : Result.Success(new FrequencyCap(perDay, perSevenDays));

    public bool IsReachedBy(RecipientSendCount sent) => sent.Today >= PerDay || sent.LastSevenDays >= PerSevenDays;

    public override string ToString() => $"{PerDay}/day, {PerSevenDays}/7 days";
}
