using TaxVision.Wallet.Application.Pricing;
using TaxVision.Wallet.Domain.Pricing;
using TaxVision.Wallet.Tests.TestDoubles;

namespace TaxVision.Wallet.Tests.Application;

/// <summary>Lectura de plataforma de los precios de campaña: versión vigente e historial, sin efectos.</summary>
public sealed class PlatformPricingQueryTests
{
    private static readonly Guid Operator = Guid.NewGuid();

    [Fact]
    public async Task Returns_the_active_version_and_the_history_newest_first()
    {
        var first = Version(1, 10_000, DateTime.UtcNow.AddDays(-30));
        var second = Version(2, 12_000, DateTime.UtcNow.AddDays(-1));
        var scheduled = Version(3, 15_000, DateTime.UtcNow.AddDays(5));
        var priceBook = new FakePriceBookRepository { Active = second };
        priceBook.History.AddRange([first, second, scheduled]);

        var result = await GetPlatformPricingHandler.Handle(new GetPlatformPricingQuery(), priceBook, default);

        Assert.True(result.IsSuccess);
        Assert.Equal(2, result.Value.Active!.Version);
        Assert.Equal([3, 2, 1], result.Value.History.Select(v => v.Version));
        Assert.Equal([false, true, false], result.Value.History.Select(v => v.IsActive));
        var sms = Assert.Single(result.Value.History[0].Rates);
        Assert.Equal("Sms", sms.Channel);
        Assert.Equal(15_000, sms.UnitPriceMicros);
    }

    [Fact]
    public async Task Without_any_version_there_is_no_active_one_and_no_error()
    {
        var priceBook = new FakePriceBookRepository { Active = null };

        var result = await GetPlatformPricingHandler.Handle(new GetPlatformPricingQuery(), priceBook, default);

        Assert.True(result.IsSuccess);
        Assert.Null(result.Value.Active);
        Assert.Empty(result.Value.History);
    }

    private static PriceBookVersion Version(int version, long sms, DateTime effective) =>
        PriceBookVersion
            .Publish(version, new Dictionary<PriceChannel, long> { [PriceChannel.Sms] = sms }, Operator, effective)
            .Value;
}
