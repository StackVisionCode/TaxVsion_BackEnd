using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Campaigns.Application.Runs.Abstractions;
using TaxVision.Campaigns.Application.Runs.Commands;
using TaxVision.Campaigns.Application.Runs.DomainEvents;
using TaxVision.Campaigns.Domain.Campaigns;
using TaxVision.Campaigns.Domain.Runs.Events;
using TaxVision.Campaigns.Tests.Fakes;

namespace TaxVision.Campaigns.Tests.Application;

/// <summary>PW-06 (D-39): la devolución al saldo de un mensaje de campaña que no se entregó.</summary>
public sealed class RefundCampaignUnitHandlerTests
{
    [Theory]
    [InlineData(CampaignChannel.Email, true)]
    [InlineData(CampaignChannel.Sms, true)]
    [InlineData(CampaignChannel.Push, false)]
    [InlineData(CampaignChannel.InApp, false)]
    public void Only_paid_channels_are_returned(CampaignChannel channel, bool refunded)
    {
        var lost = new CampaignUnitLostDomainEvent(
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            channel,
            DateTime.UtcNow
        );

        Assert.Equal(refunded, CampaignUnitLostDomainEventHandler.Handle(lost) is not null);
    }

    [Fact]
    public async Task It_asks_the_wallet_for_that_message_of_that_run()
    {
        var wallet = new FakeRefunds(WalletRefundOutcome.Refunded);
        var bus = new FakeMessageBus();
        var command = new RefundCampaignUnitCommand(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), DateTime.UtcNow);

        await HandleAsync(command, wallet, bus);

        Assert.Equal(("campaign-run", command.RunId, command.RecipientId), Assert.Single(wallet.Calls));
        Assert.Empty(bus.Published);
    }

    [Fact]
    public async Task It_waits_while_the_run_is_not_settled_and_gives_up_after_a_day()
    {
        var wallet = new FakeRefunds(WalletRefundOutcome.NotSettledYet);
        var bus = new FakeMessageBus();
        var command = new RefundCampaignUnitCommand(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), DateTime.UtcNow);

        await HandleAsync(command, wallet, bus);
        await HandleAsync(command with { Attempt = RefundCampaignUnitHandler.MaxAttempts }, wallet, bus);

        Assert.Equal(2, Assert.Single(bus.OfType<RefundCampaignUnitCommand>()).Attempt);
    }

    private static Task HandleAsync(RefundCampaignUnitCommand command, FakeRefunds wallet, FakeMessageBus bus) =>
        RefundCampaignUnitHandler.Handle(
            command,
            wallet,
            bus,
            NullLogger<RefundCampaignUnitCommand>.Instance,
            CancellationToken.None
        );

    private sealed class FakeRefunds(WalletRefundOutcome outcome) : IWalletRefundClient
    {
        public List<(string ReferenceType, Guid ReferenceId, Guid UnitId)> Calls { get; } = [];

        public Task<WalletRefundOutcome> RefundUnitAsync(
            Guid tenantId,
            string referenceType,
            Guid referenceId,
            Guid unitId,
            DateTime lostAtUtc,
            CancellationToken ct = default
        )
        {
            Calls.Add((referenceType, referenceId, unitId));
            return Task.FromResult(outcome);
        }
    }
}
