using BuildingBlocks.Results;
using TaxVision.CloudStorage.Application.Platform;
using TaxVision.CloudStorage.Domain.Providers;
using TaxVision.CloudStorage.Tests.Application;
using TaxVision.CloudStorage.Tests.TestDoubles;

namespace TaxVision.CloudStorage.Tests.ExternalDrive;

/// <summary>Consultar drives conectados queda en la auditoría como lectura sensible.</summary>
public sealed class ConnectedDrivesTests
{
    private static readonly ConnectedDriveFilter NoFilter = new(null, null, null, null, null);
    private readonly Reader _reader = new();
    private readonly FakeMessageBus _bus = new();

    [Fact]
    public async Task Listing_is_audited_for_the_office()
    {
        var result = await ListAsync(NoFilter with { TenantId = Reader.Office }, 25);

        Assert.True(result.IsSuccess);
        var audit = OperatorStamps.SingleAudit(_bus.Published);
        Assert.Equal(CloudStorageOperatorAudit.ConnectedDrivesListed, audit.Action);
        Assert.True(audit.IsSensitiveRead);
        Assert.Equal(Reader.Office, audit.TargetTenantId);
    }

    [Fact]
    public async Task A_page_out_of_range_reads_nothing()
    {
        Assert.Equal(ConnectedDriveErrors.Pagination, (await ListAsync(NoFilter, 101)).Error);
        OperatorStamps.NoAudit(_bus.Published);
    }

    [Fact]
    public async Task The_history_is_audited_and_an_unknown_drive_is_not_found()
    {
        Assert.True((await HistoryAsync(CloudProviderIds.Dropbox)).IsSuccess);
        var audit = OperatorStamps.SingleAudit(_bus.Published);
        Assert.Equal(CloudStorageOperatorAudit.ConnectedDriveHistoryRead, audit.Action);
        Assert.True(audit.IsSensitiveRead);

        Assert.Equal(ConnectedDriveErrors.NotFound, (await HistoryAsync(CloudProviderIds.OneDrive)).Error);
        Assert.Equal(ConnectedDriveErrors.NotFound, (await HistoryAsync("another-cloud")).Error);
        OperatorStamps.SingleAudit(_bus.Published);
    }

    private Task<Result<ConnectedDrivesResponse>> ListAsync(ConnectedDriveFilter filter, int size) =>
        ConnectedDrivesHandler.Handle(
            new ListConnectedDrivesQuery(filter, 1, size, OperatorStamps.Operator),
            _reader,
            _bus,
            CancellationToken.None
        );

    private Task<Result<ConnectedDriveHistoryResponse>> HistoryAsync(string provider) =>
        ConnectedDrivesHandler.Handle(
            new GetConnectedDriveHistoryQuery(Reader.Office, provider, OperatorStamps.Operator),
            _reader,
            _bus,
            CancellationToken.None
        );

    private sealed class Reader : IConnectedDrivesReader
    {
        public static readonly Guid Office = Guid.NewGuid();

        public Task<ConnectedDrivesResponse> ListAsync(
            ConnectedDriveFilter filter,
            int page,
            int size,
            CancellationToken ct
        ) => Task.FromResult(new ConnectedDrivesResponse(new ConnectedDriveTotals(0, 0, 0), 0, page, size, []));

        public Task<ConnectedDriveHistoryResponse> ReadHistoryAsync(
            Guid tenantId,
            string provider,
            int max,
            CancellationToken ct
        ) =>
            Task.FromResult(
                new ConnectedDriveHistoryResponse(
                    tenantId,
                    provider,
                    provider == CloudProviderIds.Dropbox
                        ? [new DriveHistoryItem("Active", "Connected", "o***@firm.com", null, DateTime.UtcNow)]
                        : []
                )
            );
    }
}
