using TaxVision.Wallet.Application.Platform;
using TaxVision.Wallet.Tests.TestDoubles;

namespace TaxVision.Wallet.Tests.Application;

/// <summary>F3-02 (PC-15): un operador que mira el saldo, el libro o el gasto de una oficina deja rastro (filtros y conteos, sin filas).</summary>
public sealed class PlatformWalletReadAuditTests
{
    private static readonly Guid TenantId = Guid.NewGuid();
    private readonly FakeUnitOfWork _unitOfWork = new();
    private readonly (Wolverine.IMessageBus Bus, List<object> Published) _bus = RecordingMessageBus.Create();

    [Fact]
    public async Task Viewing_the_balance_is_a_sensitive_read()
    {
        var result = await GetPlatformWalletHandler.Handle(
            new GetPlatformWalletQuery(TenantId, OperatorStamps.Operator),
            new FakeWalletRepository(),
            _unitOfWork,
            _bus.Bus,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        var audit = OperatorStamps.SingleAudit(_bus.Published);
        Assert.Equal(WalletOperatorAudit.WalletViewed, audit.Action);
        Assert.Equal(TenantId, audit.TargetTenantId);
        Assert.True(audit.IsSensitiveRead);
    }

    [Fact]
    public async Task Viewing_the_ledger_is_a_sensitive_read()
    {
        var result = await ListPlatformLedgerHandler.Handle(
            new ListPlatformLedgerQuery(TenantId, 1, 20, Operator: OperatorStamps.Operator),
            new FakeWalletActivityReader(),
            new FakeOfficeTimeZone(),
            _unitOfWork,
            _bus.Bus,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        var audit = OperatorStamps.SingleAudit(_bus.Published);
        Assert.Equal(WalletOperatorAudit.LedgerViewed, audit.Action);
        Assert.Equal(TenantId, audit.TargetTenantId);
        Assert.True(audit.IsSensitiveRead);
    }

    [Fact]
    public async Task Viewing_the_spend_summary_is_a_sensitive_read()
    {
        var result = await GetPlatformWalletSummaryHandler.Handle(
            new GetPlatformWalletSummaryQuery(TenantId, null, null, OperatorStamps.Operator),
            new FakeWalletActivityReader(),
            new FakeWalletRepository(),
            new FakeOfficeTimeZone(),
            TimeProvider.System,
            _unitOfWork,
            _bus.Bus,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        var audit = OperatorStamps.SingleAudit(_bus.Published);
        Assert.Equal(WalletOperatorAudit.SummaryViewed, audit.Action);
        Assert.Equal(TenantId, audit.TargetTenantId);
        Assert.True(audit.IsSensitiveRead);
    }

    [Fact]
    public async Task Without_an_operator_nothing_is_recorded()
    {
        await GetPlatformWalletHandler.Handle(
            new GetPlatformWalletQuery(TenantId),
            new FakeWalletRepository(),
            _unitOfWork,
            _bus.Bus,
            CancellationToken.None
        );

        OperatorStamps.NoAudit(_bus.Published);
    }
}
