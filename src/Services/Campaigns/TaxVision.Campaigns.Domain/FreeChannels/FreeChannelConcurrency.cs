namespace TaxVision.Campaigns.Domain.FreeChannels;

/// <summary>CMP-016/018: runs con Push o In-App abiertos a la vez por oficina (clave de la foto de derechos).</summary>
public static class FreeChannelConcurrency
{
    public static bool AllowsAnother(int openRuns, int maxOpenRuns) => openRuns < maxOpenRuns;
}
