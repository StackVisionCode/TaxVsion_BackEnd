using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using TaxVision.Wallet.Application.Platform;
using TaxVision.Wallet.Application.Pricing;
using TaxVision.Wallet.Tests.TestDoubles;

namespace TaxVision.Wallet.Tests.Application;

/// <summary>V2-F2-L06: publicar precios del Wallet deja un registro de operador cuando lo hace un PlatformAdmin.</summary>
public sealed class PublishPricesOperatorAuditTests
{
    [Fact]
    public async Task Operator_publish_records_version_and_channels()
    {
        var (bus, published) = RecordingMessageBus.Create();
        var unitOfWork = new FakeUnitOfWork();

        var result = await PublishAsync(bus, unitOfWork, OperatorStamps.Operator);

        Assert.True(result.IsSuccess);
        var audit = OperatorStamps.SingleAudit(published);
        Assert.Equal(WalletOperatorAudit.PricesPublished, audit.Action);
        Assert.Equal(OperatorStamps.OperatorId, audit.OperatorUserId);
        Assert.Equal(result.Value.Version.ToString(), audit.ResourceId);
        Assert.Contains("Sms", audit.AfterJson);
        Assert.Equal(1, unitOfWork.SaveCount);
    }

    [Fact]
    public async Task Without_stamp_nothing_is_recorded()
    {
        var (bus, published) = RecordingMessageBus.Create();

        var result = await PublishAsync(bus, new FakeUnitOfWork(), stamp: null);

        Assert.True(result.IsSuccess);
        OperatorStamps.NoAudit(published);
    }

    private static Task<BuildingBlocks.Results.Result<RatesView>> PublishAsync(
        Wolverine.IMessageBus bus,
        FakeUnitOfWork unitOfWork,
        PlatformOperatorStamp? stamp
    ) =>
        PublishPricesHandler.Handle(
            new PublishPricesCommand(
                OperatorStamps.OperatorId,
                new PerChannelUnitPrices(null, 12_000, null, null),
                stamp
            ),
            new FakePriceBookRepository(),
            unitOfWork,
            bus,
            CancellationToken.None
        );
}
