using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Platform.OperatorAudit;
using BuildingBlocks.Results;
using TaxVision.Wallet.Application.Platform;
using TaxVision.Wallet.Domain.Platform;
using TaxVision.Wallet.Tests.TestDoubles;

namespace TaxVision.Wallet.Tests.Application;

/// <summary>Tope por ajuste editable desde la consola: motivo, rango y auditoría con el valor anterior.</summary>
public sealed class UpdateWalletPlatformSettingsTests
{
    private const string Reason = "Finance approved a higher per-adjustment cap";

    private readonly FakeWalletPlatformSettingsRepository _settings = new();
    private readonly FakeUnitOfWork _unitOfWork = new();
    private readonly (Wolverine.IMessageBus Bus, List<object> Published) _bus = RecordingMessageBus.Create();

    [Fact]
    public async Task Requires_a_reason()
    {
        var result = await UpdateAsync(1_000_000_000, reason: null);

        Assert.Equal(PlatformReason.Invalid.Code, result.Error.Code);
        Assert.Equal(500_000_000, _settings.Settings!.MaxAdjustmentMicros);
    }

    [Fact]
    public async Task Updates_the_cap_and_records_audit()
    {
        var result = await UpdateAsync(1_000_000_000, stamp: OperatorStamps.Operator);

        Assert.True(result.IsSuccess);
        Assert.Equal(1_000_000_000, result.Value.MaxAdjustmentMicros);
        Assert.Equal(OperatorStamps.OperatorId, _settings.Settings!.UpdatedByUserId);
        var audit = OperatorStamps.SingleAudit(_bus.Published);
        Assert.Equal(WalletOperatorAudit.PlatformSettingsUpdated, audit.Action);
        Assert.Contains("500000000", audit.BeforeJson);
        Assert.Contains("1000000000", audit.AfterJson);
        Assert.Equal(1, _unitOfWork.SaveCount);
    }

    [Fact]
    public async Task Out_of_range_is_rejected()
    {
        var result = await UpdateAsync(1);

        Assert.Equal(WalletPlatformSettingsErrors.OutOfRange, result.Error);
        Assert.Equal(0, _unitOfWork.SaveCount);
    }

    [Fact]
    public async Task Missing_row_is_created_from_defaults()
    {
        _settings.Settings = null;

        var result = await UpdateAsync(2_000_000_000);

        Assert.True(result.IsSuccess);
        Assert.Equal(2_000_000_000, _settings.Settings!.MaxAdjustmentMicros);
    }

    private Task<Result<WalletPlatformSettingsView>> UpdateAsync(
        long maxMicros,
        string? reason = Reason,
        PlatformOperatorStamp? stamp = null
    ) =>
        UpdateWalletPlatformSettingsHandler.Handle(
            new UpdateWalletPlatformSettingsCommand(OperatorStamps.OperatorId, maxMicros, reason, stamp),
            _settings,
            _unitOfWork,
            _bus.Bus,
            TimeProvider.System,
            CancellationToken.None
        );
}
