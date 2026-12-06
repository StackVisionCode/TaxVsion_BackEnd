using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using TaxVision.Campaigns.Application.FreeChannels;
using TaxVision.Campaigns.Domain.FreeChannels;
using TaxVision.Campaigns.Infrastructure;
using TaxVision.Campaigns.Tests.Fakes;

namespace TaxVision.Campaigns.Tests.Application;

/// <summary>
/// Campaigns anuncia el modo de sus cupos de Push e In-App (el de la política de plataforma) como los otros servicios
/// dueños: al arrancar y cada vez que el modo cambia. Así Subscription sabe si los hace cumplir.
/// </summary>
public sealed class FreeChannelQuotaModeSourceTests
{
    private const string Reason = "Turning on the limits for launch";
    private static readonly Guid Admin = Guid.NewGuid();
    private readonly FakeFreeChannelPolicyRepository _policies = new();
    private readonly FakeMessageBus _bus = new();

    [Fact]
    public async Task Without_a_stored_policy_both_quotas_are_announced_measuring()
    {
        var announced = await new FreeChannelQuotaModeSource(_policies).CurrentAsync(CancellationToken.None);

        Assert.Equal(
            [FreeChannelEntitlementKeys.PushRecipientsPerPeriod, FreeChannelEntitlementKeys.InAppRecipientsPerPeriod],
            announced.Select(a => a.Key)
        );
        Assert.All(
            announced,
            a =>
                Assert.Equal(
                    ("Campaigns", "Measure", FreeChannelQuotaModeSource.DefaultModeSinceUtc),
                    (a.OwnerContext, a.Mode, a.ChangedAtUtc)
                )
        );
    }

    [Fact]
    public async Task A_stored_policy_announces_its_mode()
    {
        var policy = FreeChannelPolicy.CreateDefault(TestFreeChannelGuard.Noon);
        policy.StartEnforcing(Reason, Admin, TestFreeChannelGuard.Noon);
        _policies.Policies.Add(policy);

        var announced = await new FreeChannelQuotaModeSource(_policies).CurrentAsync(CancellationToken.None);

        Assert.All(announced, a => Assert.Equal(("Enforce", TestFreeChannelGuard.Noon), (a.Mode, a.ChangedAtUtc)));
    }

    [Fact]
    public async Task Changing_the_mode_announces_both_quotas()
    {
        var result = await ChangeAsync(new ChangeFreeChannelPolicyCommand(Reason, Admin, FreeChannelsMode.Enforce));

        Assert.True(result.IsSuccess);
        var announced = _bus.OfType<QuotaEnforcementModeChangedIntegrationEvent>().ToList();
        Assert.Equal(2, announced.Count);
        Assert.All(announced, a => Assert.Equal(("Campaigns", "Enforce"), (a.OwnerContext, a.Mode)));
    }

    [Fact]
    public async Task Changing_another_value_announces_nothing()
    {
        await ChangeAsync(new ChangeFreeChannelPolicyCommand(Reason, Admin, DeviceFreshnessDays: 45));

        Assert.Empty(_bus.OfType<QuotaEnforcementModeChangedIntegrationEvent>());
    }

    [Fact]
    public void The_infrastructure_registers_the_source()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["ConnectionStrings:Default"] = "Server=model-only;Database=model-only",
                }
            )
            .Build();
        var services = new ServiceCollection();

        services.AddCampaignsInfrastructure(configuration);

        Assert.Contains(
            services,
            d => d.ServiceType == typeof(IQuotaModeSource) && d.ImplementationType == typeof(FreeChannelQuotaModeSource)
        );
    }

    private Task<BuildingBlocks.Results.Result<FreeChannelPolicyResponse>> ChangeAsync(
        ChangeFreeChannelPolicyCommand command
    ) =>
        ChangeFreeChannelPolicyHandler.Handle(
            command,
            _policies,
            new FakeUnitOfWork(),
            _bus,
            new FixedClock(TestFreeChannelGuard.Noon),
            CancellationToken.None
        );
}
