using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Platform.OperatorAudit;
using BuildingBlocks.Results;
using TaxVision.Wallet.Application.Platform;
using TaxVision.Wallet.Domain.Platform;
using TaxVision.Wallet.Domain.Wallet;
using TaxVision.Wallet.Tests.TestDoubles;
using WalletAggregate = TaxVision.Wallet.Domain.Wallet.Wallet;

namespace TaxVision.Wallet.Tests.Application;

/// <summary>Ajuste manual del operador: motivo, clave de idempotencia, tope en BD y saldo nunca negativo.</summary>
public sealed class AdjustWalletByOperatorTests
{
    private const string Reason = "Goodwill credit after support ticket 4411";
    private static readonly Guid TenantId = Guid.NewGuid();

    private readonly FakeWalletRepository _wallets = new();
    private readonly FakeWalletPlatformSettingsRepository _settings = new();
    private readonly FakeUnitOfWork _unitOfWork = new();
    private readonly (Wolverine.IMessageBus Bus, List<object> Published) _bus = RecordingMessageBus.Create();

    [Theory]
    [InlineData(null, "key-1")]
    [InlineData("short", "key-1")]
    [InlineData(Reason, null)]
    [InlineData(Reason, "   ")]
    public async Task Requires_reason_and_idempotency_key(string? reason, string? key)
    {
        var result = await AdjustAsync(10_000_000, reason, key);

        Assert.True(result.IsFailure);
        Assert.Equal(
            reason is null || reason == "short"
                ? PlatformReason.Invalid.Code
                : PlatformWalletErrors.IdempotencyKeyRequired.Code,
            result.Error.Code
        );
        Assert.Empty(_wallets.LedgerEntries);
        Assert.Equal(0, _unitOfWork.SaveCount);
    }

    [Fact]
    public async Task Credit_creates_the_wallet_and_appends_an_adjustment_entry()
    {
        var result = await AdjustAsync(25_000_000, Reason, "key-1");

        Assert.True(result.IsSuccess);
        var entry = Assert.Single(_wallets.LedgerEntries);
        Assert.Equal(MovementType.Adjustment, entry.Movement);
        Assert.Equal(25_000_000, entry.DeltaPostedMicros);
        Assert.Equal(PlatformWalletAdjustments.ReferenceType, entry.ReferenceType);
        Assert.Equal(25_000_000, result.Value.PostedMicrosAfter);
        Assert.False(result.Value.WasReplay);
        Assert.Equal(1, _unitOfWork.SaveCount);
    }

    [Fact]
    public async Task Debit_never_leaves_a_negative_balance()
    {
        var wallet = Seed(10_000_000);

        var tooMuch = await AdjustAsync(-10_000_001, Reason, "key-1");
        var exact = await AdjustAsync(-10_000_000, Reason, "key-2");

        Assert.Equal(WalletErrors.InsufficientFunds, tooMuch.Error);
        Assert.True(exact.IsSuccess);
        Assert.Equal(0, wallet.AvailableMicros);
    }

    [Fact]
    public async Task Debit_on_a_wallet_that_does_not_exist_is_insufficient_funds()
    {
        var result = await AdjustAsync(-1_000_000, Reason, "key-1");

        Assert.Equal(WalletErrors.InsufficientFunds, result.Error);
        Assert.Empty(_wallets.Wallets);
    }

    [Theory]
    [InlineData(500_000_001)]
    [InlineData(-500_000_001)]
    public async Task Amount_above_the_platform_cap_is_rejected(long amountMicros)
    {
        Seed(1_000_000_000);

        var result = await AdjustAsync(amountMicros, Reason, "key-1");

        Assert.Equal(WalletPlatformSettingsErrors.AdjustmentAboveLimit, result.Error);
    }

    [Fact]
    public async Task The_cap_comes_from_the_database_row()
    {
        _settings.Settings!.Update(2_000_000_000, Guid.NewGuid(), DateTime.UtcNow);

        var result = await AdjustAsync(1_500_000_000, Reason, "key-1");

        Assert.True(result.IsSuccess);
    }

    [Fact]
    public async Task Zero_amount_is_rejected()
    {
        var result = await AdjustAsync(0, Reason, "key-1");

        Assert.Equal(PlatformWalletErrors.AmountRequired, result.Error);
    }

    [Fact]
    public async Task Same_key_replays_without_a_second_entry()
    {
        await AdjustAsync(5_000_000, Reason, "key-1");
        var replay = await AdjustAsync(5_000_000, Reason, "key-1");
        var conflict = await AdjustAsync(6_000_000, Reason, "key-1");

        Assert.True(replay.Value.WasReplay);
        Assert.Single(_wallets.LedgerEntries);
        Assert.Equal(PlatformWalletErrors.AdjustmentConflict, conflict.Error);
    }

    [Fact]
    public async Task Records_operator_audit_with_reason_and_tenant()
    {
        await AdjustAsync(5_000_000, Reason, "key-1", OperatorStamps.Operator);

        var audit = OperatorStamps.SingleAudit(_bus.Published);
        Assert.Equal(WalletOperatorAudit.WalletAdjusted, audit.Action);
        Assert.Equal(TenantId, audit.TargetTenantId);
        Assert.Equal(Reason, audit.Reason);
        Assert.Contains("5000000", audit.AfterJson);
    }

    private WalletAggregate Seed(long postedMicros)
    {
        var wallet = WalletAggregate.Create(TenantId).Value;
        wallet.Credit(Usd(postedMicros), "topup:seed");
        _wallets.Wallets.Add(wallet);
        return wallet;
    }

    private Task<Result<PlatformWalletAdjustmentView>> AdjustAsync(
        long amountMicros,
        string? reason,
        string? key,
        PlatformOperatorStamp? stamp = null
    ) =>
        AdjustWalletByOperatorHandler.Handle(
            new AdjustWalletByOperatorCommand(TenantId, OperatorStamps.OperatorId, amountMicros, reason, key, stamp),
            _wallets,
            _settings,
            _unitOfWork,
            _bus.Bus,
            CancellationToken.None
        );
}
