using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TaxVision.Campaigns.Application.FreeChannels.Abstractions;
using TaxVision.Campaigns.Application.FreeChannels.Commands;
using TaxVision.Campaigns.Infrastructure.Jobs;
using TaxVision.Campaigns.Tests.Fakes;
using Wolverine;

namespace TaxVision.Campaigns.Tests.Infrastructure;

/// <summary>
/// PB2: el barrido de runs republica una vez al día el uso de Push e In-App de cada oficina que lo tiene en el
/// período, para que <c>me/usage</c> se corrija si se perdió un evento.
/// </summary>
public sealed class CampaignRunSweepJobFreeChannelTests
{
    private static readonly Guid First = Guid.NewGuid();
    private static readonly Guid Second = Guid.NewGuid();
    private static readonly DateTime Morning = new(2026, 11, 29, 9, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task The_usage_is_republished_once_a_day_for_each_office_with_usage()
    {
        var bus = new FakeMessageBus();
        var invoked = new List<RepublishFreeChannelUsageCommand>();
        bus.OnInvoke = message =>
        {
            invoked.Add((RepublishFreeChannelUsageCommand)message);
            return Task.FromResult<object?>(null);
        };
        var job = Job(bus, new FakeUsageReader([First, Second]));

        await job.RepublishFreeChannelUsageAsync(Morning, CancellationToken.None);
        await job.RepublishFreeChannelUsageAsync(Morning.AddHours(8), CancellationToken.None);
        await job.RepublishFreeChannelUsageAsync(Morning.AddDays(1), CancellationToken.None);

        Assert.Equal([First, Second, First, Second], invoked.Select(command => command.TenantId));
    }

    private static CampaignRunSweepJob Job(IMessageBus bus, IFreeChannelQuotaUsageReader reader)
    {
        var services = new ServiceCollection();
        services.AddSingleton(bus);
        services.AddSingleton(reader);
        return new CampaignRunSweepJob(
            services.BuildServiceProvider(),
            new StaticOptionsMonitor(new CampaignRunSweepOptions()),
            NullLogger<CampaignRunSweepJob>.Instance
        );
    }

    private sealed class FakeUsageReader(IReadOnlyList<Guid> withUsage) : IFreeChannelQuotaUsageReader
    {
        public Task<IReadOnlyList<Guid>> ListTenantsWithExpiredReservationsAsync(
            DateTime nowUtc,
            CancellationToken ct
        ) => Task.FromResult<IReadOnlyList<Guid>>([]);

        public Task<IReadOnlyList<Guid>> ListTenantsWithUsageSinceAsync(DateTime sinceUtc, CancellationToken ct) =>
            Task.FromResult(withUsage);
    }

    private sealed class StaticOptionsMonitor(CampaignRunSweepOptions value) : IOptionsMonitor<CampaignRunSweepOptions>
    {
        public CampaignRunSweepOptions CurrentValue => value;

        public CampaignRunSweepOptions Get(string? name) => value;

        public IDisposable? OnChange(Action<CampaignRunSweepOptions, string?> listener) => null;
    }
}
