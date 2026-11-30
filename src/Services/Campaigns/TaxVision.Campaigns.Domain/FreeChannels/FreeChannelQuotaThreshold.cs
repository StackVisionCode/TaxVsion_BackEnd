using TaxVision.Campaigns.Domain.ChannelControl;

namespace TaxVision.Campaigns.Domain.FreeChannels;

/// <summary>Umbrales de la cuota gratuita (lo usado más lo reservado frente al límite): 80 % avisa, 100 % agota.</summary>
public static class FreeChannelQuotaThreshold
{
    public const int ApproachingPercent = 80;
    public const int ReachedPercent = 100;

    /// <summary>El umbral que cruzó un cambio de <paramref name="before"/> a <paramref name="after"/>, o null.</summary>
    public static int? Crossed(long before, long after, long limit)
    {
        if (limit <= 0 || after <= before)
            return null;
        if (Reaches(before, limit, ReachedPercent))
            return null;
        if (Reaches(after, limit, ReachedPercent))
            return ReachedPercent;
        return !Reaches(before, limit, ApproachingPercent) && Reaches(after, limit, ApproachingPercent)
            ? ApproachingPercent
            : null;
    }

    /// <summary>Estado derivado del canal: <c>LimitReached</c>, <c>ApproachingLimit</c> o null (disponible).</summary>
    public static CampaignChannelState? StateFor(long consumed, long limit)
    {
        if (Reaches(consumed, Math.Max(limit, 0), ReachedPercent))
            return CampaignChannelState.LimitReached;
        return limit > 0 && Reaches(consumed, limit, ApproachingPercent) ? CampaignChannelState.ApproachingLimit : null;
    }

    private static bool Reaches(long consumed, long limit, int percent) => consumed * 100 >= limit * (long)percent;
}
