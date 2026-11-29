namespace TaxVision.Campaigns.Domain.FreeChannels;

/// <summary>CMP-016: runs con Push o In-App abiertos a la vez por oficina.</summary>
public static class FreeChannelConcurrency
{
    public const int MaxOpenRuns = 2;

    public static bool AllowsAnother(int openRuns) => openRuns < MaxOpenRuns;
}
