using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Platform.OperatorAudit;
using BuildingBlocks.Results;
using TaxVision.Wallet.Application.Platform;
using TaxVision.Wallet.Domain.Wallet;
using TaxVision.Wallet.Tests.TestDoubles;
using WalletAggregate = TaxVision.Wallet.Domain.Wallet.Wallet;

namespace TaxVision.Wallet.Tests.Application;

/// <summary>Congelar y descongelar desde la consola: motivo, error de dominio si no cambia y auditoría.</summary>
public sealed class SetWalletFrozenByOperatorTests
{
    private const string Reason = "Chargeback investigation opened by finance";
    private static readonly Guid TenantId = Guid.NewGuid();

    private readonly FakeWalletRepository _wallets = new();
    private readonly FakeUnitOfWork _unitOfWork = new();
    private readonly (Wolverine.IMessageBus Bus, List<object> Published) _bus = RecordingMessageBus.Create();

    [Fact]
    public async Task Requires_a_reason()
    {
        var result = await SetAsync(frozen: true, reason: "short");

        Assert.Equal(PlatformReason.Invalid.Code, result.Error.Code);
        Assert.Equal(0, _unitOfWork.SaveCount);
    }

    [Fact]
    public async Task Freeze_blocks_holds_and_records_audit()
    {
        var wallet = Seed();

        var result = await SetAsync(frozen: true, stamp: OperatorStamps.Operator);

        Assert.True(result.IsSuccess);
        Assert.Equal(WalletStatus.Frozen, wallet.Status);
        Assert.Equal(WalletErrors.Frozen, wallet.Reserve(Usd(1), "reserve:x").Error);
        var audit = OperatorStamps.SingleAudit(_bus.Published);
        Assert.Equal(WalletOperatorAudit.WalletFrozen, audit.Action);
        Assert.Equal(TenantId, audit.TargetTenantId);
        Assert.Equal(Reason, audit.Reason);
        Assert.Equal(1, _unitOfWork.SaveCount);
    }

    [Fact]
    public async Task Freeze_twice_returns_error_without_saving_again()
    {
        Seed();
        await SetAsync(frozen: true);

        var second = await SetAsync(frozen: true);

        Assert.Equal(WalletErrors.AlreadyFrozen, second.Error);
        Assert.Equal(1, _unitOfWork.SaveCount);
    }

    [Fact]
    public async Task Freeze_creates_the_wallet_when_the_office_has_none()
    {
        var result = await SetAsync(frozen: true);

        Assert.True(result.IsSuccess);
        Assert.Equal(WalletStatus.Frozen, Assert.Single(_wallets.Wallets).Status);
    }

    [Fact]
    public async Task Unfreeze_records_its_own_action()
    {
        var wallet = Seed();
        wallet.Freeze();

        var result = await SetAsync(frozen: false, stamp: OperatorStamps.Operator);

        Assert.True(result.IsSuccess);
        Assert.Equal(WalletStatus.Active, wallet.Status);
        Assert.Equal(WalletOperatorAudit.WalletUnfrozen, OperatorStamps.SingleAudit(_bus.Published).Action);
    }

    [Fact]
    public async Task Unfreeze_without_wallet_is_not_found()
    {
        var result = await SetAsync(frozen: false);

        Assert.Equal(WalletErrors.NotFound, result.Error);
    }

    private WalletAggregate Seed()
    {
        var wallet = WalletAggregate.Create(TenantId).Value;
        _wallets.Wallets.Add(wallet);
        return wallet;
    }

    private Task<Result<PlatformWalletView>> SetAsync(
        bool frozen,
        string? reason = Reason,
        PlatformOperatorStamp? stamp = null
    ) =>
        SetWalletFrozenByOperatorHandler.Handle(
            new SetWalletFrozenByOperatorCommand(TenantId, frozen, reason, stamp),
            _wallets,
            _unitOfWork,
            _bus.Bus,
            CancellationToken.None
        );
}
