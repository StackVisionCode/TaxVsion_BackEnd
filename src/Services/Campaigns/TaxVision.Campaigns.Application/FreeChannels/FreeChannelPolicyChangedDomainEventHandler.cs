using TaxVision.Campaigns.Application.FreeChannels.Abstractions;
using TaxVision.Campaigns.Domain.FreeChannels;

namespace TaxVision.Campaigns.Application.FreeChannels;

/// <summary>Después del commit, esta instancia deja de usar la política en caché; las demás, al vencer la caché.</summary>
public static class FreeChannelPolicyChangedDomainEventHandler
{
    public static Task Handle(FreeChannelPolicyChangedDomainEvent changed, IFreeChannelLimitsReader limits)
    {
        limits.Invalidate();
        return Task.CompletedTask;
    }
}
