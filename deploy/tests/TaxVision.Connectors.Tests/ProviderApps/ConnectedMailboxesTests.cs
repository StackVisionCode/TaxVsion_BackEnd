using System.Text.Json;
using TaxVision.Connectors.Application.Platform;
using TaxVision.Connectors.Tests.OAuth;
using TaxVision.Connectors.Tests.TestDoubles;

namespace TaxVision.Connectors.Tests.ProviderApps;

/// <summary>Consultar cuentas conectadas queda en la auditoría como lectura sensible, sin direcciones.</summary>
public sealed class ConnectedMailboxesTests
{
    private static readonly ConnectedMailboxFilter NoFilter = new(null, null, null, null, null, null);
    private readonly Reader _reader = new();
    private readonly FakeMessageBus _bus = new();

    [Fact]
    public async Task Listing_is_audited_without_addresses()
    {
        var filter = NoFilter with { TenantId = Reader.Office };
        var result = await ConnectedMailboxesHandler.Handle(
            new ListConnectedMailboxesQuery(filter, 1, 25, OperatorStamps.Operator),
            _reader,
            _bus,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        var audit = OperatorStamps.SingleAudit(_bus.Published);
        Assert.Equal(ConnectorsOperatorAudit.ConnectedMailboxesListed, audit.Action);
        Assert.True(audit.IsSensitiveRead);
        Assert.Equal(Reader.Office, audit.TargetTenantId);
        Assert.DoesNotContain("@", JsonSerializer.Serialize(audit));
    }

    [Theory]
    [InlineData(0, 25)]
    [InlineData(1, 0)]
    [InlineData(1, 101)]
    public async Task A_page_out_of_range_reads_nothing(int page, int size)
    {
        var result = await ConnectedMailboxesHandler.Handle(
            new ListConnectedMailboxesQuery(NoFilter, page, size, OperatorStamps.Operator),
            _reader,
            _bus,
            CancellationToken.None
        );

        Assert.Equal(ConnectedMailboxErrors.Pagination, result.Error);
        OperatorStamps.NoAudit(_bus.Published);
    }

    [Fact]
    public async Task The_history_is_audited_and_an_unknown_account_is_not_found()
    {
        var found = await HistoryAsync(Reader.Account);
        Assert.True(found.IsSuccess);
        var audit = OperatorStamps.SingleAudit(_bus.Published);
        Assert.Equal(ConnectorsOperatorAudit.ConnectedMailboxHistoryRead, audit.Action);
        Assert.True(audit.IsSensitiveRead);
        Assert.Equal(Reader.Office, audit.TargetTenantId);

        Assert.Equal(ConnectedMailboxErrors.NotFound, (await HistoryAsync(Guid.NewGuid())).Error);
        OperatorStamps.SingleAudit(_bus.Published);
    }

    private Task<BuildingBlocks.Results.Result<ConnectedMailboxHistoryResponse>> HistoryAsync(Guid accountId) =>
        ConnectedMailboxesHandler.Handle(
            new GetConnectedMailboxHistoryQuery(accountId, OperatorStamps.Operator),
            _reader,
            _bus,
            CancellationToken.None
        );

    private sealed class Reader : IConnectedMailboxesReader
    {
        public static readonly Guid Office = Guid.NewGuid();
        public static readonly Guid Account = Guid.NewGuid();

        public Task<ConnectedMailboxesResponse> ListAsync(
            ConnectedMailboxFilter filter,
            int page,
            int size,
            CancellationToken ct
        ) => Task.FromResult(new ConnectedMailboxesResponse(new ConnectedMailboxTotals(0, 0, 0), 0, page, size, []));

        public Task<ConnectedMailboxHistoryResponse?> FindHistoryAsync(Guid accountId, int max, CancellationToken ct) =>
            Task.FromResult(accountId == Account ? new ConnectedMailboxHistoryResponse(Account, Office, []) : null);
    }
}
