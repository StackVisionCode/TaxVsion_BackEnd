using BuildingBlocks.Messaging.WalletIntegrationEvents;
using TaxVision.Wallet.Application.Pricing;
using TaxVision.Wallet.Domain.Pricing;
using TaxVision.Wallet.Tests.TestDoubles;

namespace TaxVision.Wallet.Tests.Application;

/// <summary>PW-15 (D-20): una suba de precio del Wallet rige con 30 días de aviso; una baja rige ya.</summary>
public sealed class PublishPricesNoticeTests
{
    [Fact]
    public async Task A_price_increase_takes_effect_after_the_notice_period()
    {
        var before = DateTime.UtcNow;

        var result = await PublishAsync(new FakePriceBookRepository(), sms: 12_000);

        Assert.True(result.IsSuccess);
        Assert.True(result.Value.EffectiveFromUtc >= before.AddDays(PriceBookVersion.IncreaseNoticeDays));
    }

    [Fact]
    public async Task A_price_decrease_takes_effect_now()
    {
        var result = await PublishAsync(new FakePriceBookRepository(), sms: 8_000);

        Assert.True(result.IsSuccess);
        Assert.True(result.Value.EffectiveFromUtc <= DateTime.UtcNow);
    }

    [Fact]
    public async Task Going_back_to_todays_price_cancels_the_scheduled_increase_right_away()
    {
        var prices = WithScheduledIncrease();

        var result = await PublishAsync(prices, sms: 10_000);

        Assert.True(result.IsSuccess);
        Assert.Equal(3, result.Value.Version);
        Assert.True(result.Value.EffectiveFromUtc <= DateTime.UtcNow);
    }

    [Fact]
    public async Task Cancelling_a_scheduled_increase_tells_every_office_with_a_wallet()
    {
        var prices = WithScheduledIncrease();
        prices.Offices.AddRange([Guid.NewGuid(), Guid.NewGuid()]);
        var (bus, published) = RecordingMessageBus.Create();

        await PublishAsync(prices, sms: 10_000, bus);

        var notices = published.OfType<WalletPriceIncreaseCancelledIntegrationEvent>().ToList();
        Assert.Equal(prices.Offices, notices.Select(n => n.TenantId));
        Assert.All(
            notices,
            notice =>
            {
                Assert.Equal(ScheduledAt, notice.PlannedForUtc);
                Assert.Equal(new WalletMessagePrice("Sms", 10_000), Assert.Single(notice.Prices));
            }
        );
        Assert.Empty(published.OfType<WalletPriceIncreaseScheduledIntegrationEvent>());
    }

    [Fact]
    public async Task Replacing_the_scheduled_increase_with_another_only_announces_the_new_one()
    {
        var prices = WithScheduledIncrease();
        prices.Offices.Add(Guid.NewGuid());
        var (bus, published) = RecordingMessageBus.Create();

        await PublishAsync(prices, sms: 12_000, bus);

        Assert.Single(published.OfType<WalletPriceIncreaseScheduledIntegrationEvent>());
        Assert.Empty(published.OfType<WalletPriceIncreaseCancelledIntegrationEvent>());
    }

    private static readonly DateTime ScheduledAt = DateTime.UtcNow.AddDays(20);

    private static FakePriceBookRepository WithScheduledIncrease()
    {
        var prices = new FakePriceBookRepository();
        var scheduled = PriceBookVersion
            .Publish(2, new Dictionary<PriceChannel, long> { [PriceChannel.Sms] = 15_000 }, Guid.NewGuid(), ScheduledAt)
            .Value;
        prices.History.AddRange([prices.Active!, scheduled]);
        prices.MaxVersion = 2;
        return prices;
    }

    [Fact]
    public async Task A_price_increase_tells_every_office_with_a_wallet()
    {
        var prices = new FakePriceBookRepository();
        prices.Offices.AddRange([Guid.NewGuid(), Guid.NewGuid()]);
        var (bus, published) = RecordingMessageBus.Create();

        var result = await PublishAsync(prices, sms: 12_000, bus);

        var notices = published.OfType<WalletPriceIncreaseScheduledIntegrationEvent>().ToList();
        Assert.Equal(prices.Offices, notices.Select(n => n.TenantId));
        Assert.All(
            notices,
            notice =>
            {
                Assert.Equal(result.Value.EffectiveFromUtc, notice.EffectiveFromUtc);
                Assert.Equal(new WalletPriceIncrease("Sms", 10_000, 12_000), Assert.Single(notice.Increases));
                Assert.NotEmpty(notice.CorrelationId);
            }
        );
    }

    [Fact]
    public async Task A_price_decrease_tells_nobody()
    {
        var prices = new FakePriceBookRepository();
        prices.Offices.Add(Guid.NewGuid());
        var (bus, published) = RecordingMessageBus.Create();

        await PublishAsync(prices, sms: 8_000, bus);

        Assert.Empty(published.OfType<WalletPriceIncreaseScheduledIntegrationEvent>());
        Assert.Empty(published.OfType<WalletPriceIncreaseCancelledIntegrationEvent>());
    }

    private static Task<BuildingBlocks.Results.Result<RatesView>> PublishAsync(
        FakePriceBookRepository prices,
        long sms,
        Wolverine.IMessageBus? bus = null
    )
    {
        bus ??= RecordingMessageBus.Create().Bus;
        return PublishPricesHandler.Handle(
            new PublishPricesCommand(Guid.NewGuid(), new PerChannelUnitPrices(null, sms, null, null)),
            prices,
            new FakeUnitOfWork(),
            bus,
            CancellationToken.None
        );
    }
}
