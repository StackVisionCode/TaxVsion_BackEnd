using Microsoft.Extensions.Caching.Memory;
using TaxVision.Campaigns.Application.Campaigns.Channels;
using TaxVision.Campaigns.Application.FreeChannels;
using TaxVision.Campaigns.Application.FreeChannels.Abstractions;
using TaxVision.Campaigns.Domain.Campaigns;
using TaxVision.Campaigns.Domain.FreeChannels;
using TaxVision.Campaigns.Infrastructure.FreeChannels;
using TaxVision.Campaigns.Tests.Fakes;

namespace TaxVision.Campaigns.Tests.Infrastructure;

/// <summary>La política se lee de la base con una caché local corta; un cambio la invalida en esta instancia.</summary>
public sealed class CachedFreeChannelLimitsReaderTests
{
    private readonly FakeFreeChannelPolicyRepository _policies = new();
    private readonly MemoryCache _cache = new(new MemoryCacheOptions());

    private CachedFreeChannelLimitsReader Reader() => new(_policies, _cache);

    [Fact]
    public async Task Without_a_stored_policy_the_reader_gives_the_approved_defaults()
    {
        var limits = await Reader().GetAsync(CancellationToken.None);

        Assert.Equal(FreeChannelPolicy.CreateDefault(DateTime.UtcNow).Limits, limits);
    }

    [Fact]
    public async Task Two_reads_hit_the_database_once()
    {
        await Reader().GetAsync(CancellationToken.None);
        await Reader().GetAsync(CancellationToken.None);

        Assert.Equal(1, _policies.LimitReads);
    }

    [Fact]
    public async Task A_change_invalidates_the_cached_policy()
    {
        await Reader().GetAsync(CancellationToken.None);
        var policy = FreeChannelPolicy.CreateDefault(DateTime.UtcNow);
        policy.StartEnforcing("Go", Guid.NewGuid(), DateTime.UtcNow);
        _policies.Policies.Add(policy);

        await FreeChannelPolicyChangedDomainEventHandler.Handle(
            (FreeChannelPolicyChangedDomainEvent)policy.DomainEvents.Single(),
            Reader()
        );
        var limits = await Reader().GetAsync(CancellationToken.None);

        Assert.Equal(FreeChannelsMode.Enforce, limits.Mode);
        Assert.Equal(2, _policies.LimitReads);
    }

    [Fact]
    public async Task Switching_push_off_reaches_the_channel_rule_once_the_cache_is_invalidated()
    {
        var channels = new CampaignChannelAvailability(Reader());
        Assert.True(await channels.IsAvailableAsync(CampaignChannel.Push, CancellationToken.None));
        var policy = FreeChannelPolicy.CreateDefault(DateTime.UtcNow);
        policy.DisablePush("Pause push", Guid.NewGuid(), DateTime.UtcNow);
        _policies.Policies.Add(policy);

        var stale = await channels.IsAvailableAsync(CampaignChannel.Push, CancellationToken.None);
        await FreeChannelPolicyChangedDomainEventHandler.Handle(
            (FreeChannelPolicyChangedDomainEvent)policy.DomainEvents.Single(),
            Reader()
        );

        Assert.True(stale);
        Assert.False(await channels.IsAvailableAsync(CampaignChannel.Push, CancellationToken.None));
    }
}
