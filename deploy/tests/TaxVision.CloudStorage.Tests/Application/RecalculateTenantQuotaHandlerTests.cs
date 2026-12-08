using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using TaxVision.CloudStorage.Application.Platform;
using TaxVision.CloudStorage.Application.Quotas;
using TaxVision.CloudStorage.Domain.Files;
using TaxVision.CloudStorage.Domain.Quotas;

namespace TaxVision.CloudStorage.Tests.Application;

/// <summary>Reposición de CST-5: fija los contadores desde Files con la misma regla que QuotaFootprint.</summary>
public sealed class RecalculateTenantQuotaHandlerTests
{
    private const string Sha256 = "dddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddd";
    private readonly Guid _tenantId = Guid.NewGuid();
    private readonly FakeFileObjectRepository _files = new();
    private readonly FakeStorageLimitRepository _limits = new();
    private readonly FakeStorageReservationRepository _reservations = new();
    private readonly FakeStorageAuditRepository _audit = new();
    private readonly FakeUnitOfWork _unitOfWork = new();
    private readonly FakeMessageBus _bus = new();

    [Fact]
    public async Task Handle_SetsCountersFromFilesAndAudits()
    {
        var limit = TenantStorageLimit.Create(_tenantId, "starter", 10_000, 10_000);
        limit.Reserve(900);
        limit.Commit(700);
        _limits.Seed(limit);
        _files.Seed(Available(100));
        _files.Seed(Pending(20));
        _files.Seed(Infected(50));
        var deleted = Available(30);
        deleted.SoftDelete(DateTime.UtcNow, TimeSpan.FromDays(30));
        _files.Seed(deleted);

        var result = await HandleAsync();

        Assert.True(result.IsSuccess);
        Assert.Equal(130, limit.UsedBytes);
        Assert.Equal(20, limit.ReservedBytes);
        Assert.Equal(700, result.Value.UsedBytesBefore);
        Assert.Equal(200, result.Value.ReservedBytesBefore);
        Assert.Equal("quota.recalculated", Assert.Single(_audit.Logs).Action);
        Assert.Equal(1, _unitOfWork.SaveChangesCallCount);
    }

    [Fact]
    public async Task Handle_KeepsWhatRunningOperationsReserved()
    {
        var limit = TenantStorageLimit.Create(_tenantId, "starter", 10_000, 10_000);
        _limits.Seed(limit);
        _files.Seed(Pending(20));
        _reservations.Add(StorageReservation.Open(_tenantId, Guid.NewGuid(), "signature", 300, DateTime.UtcNow));
        _reservations.Reservations[0].Take(100);
        _reservations.HeldReservedBytes = 7;

        await HandleAsync();

        Assert.Equal(227, limit.ReservedBytes);
    }

    [Fact]
    public async Task Handle_RunTwice_LeavesTheSameCounters()
    {
        var limit = TenantStorageLimit.Create(_tenantId, "starter", 10_000, 10_000);
        _limits.Seed(limit);
        _files.Seed(Available(100));

        await HandleAsync();
        await HandleAsync();

        Assert.Equal(100, limit.UsedBytes);
        Assert.Equal(0, limit.ReservedBytes);
    }

    [Fact]
    public async Task Handle_WithOperatorStamp_RecordsCountersBeforeAndAfter()
    {
        var limit = TenantStorageLimit.Create(_tenantId, "starter", 10_000, 10_000);
        limit.Reserve(500);
        limit.Commit(500);
        _limits.Seed(limit);
        _files.Seed(Available(100));

        await HandleAsync(TestDoubles.OperatorStamps.Operator);

        var record = TestDoubles.OperatorStamps.SingleAudit(_bus.Published);
        Assert.Equal(CloudStorageOperatorAudit.QuotaRecalculated, record.Action);
        Assert.Equal(_tenantId, record.TargetTenantId);
        Assert.Equal(_tenantId.ToString(), record.ResourceId);
        Assert.Contains("\"usedBytes\":500", record.BeforeJson);
        Assert.Contains("\"usedBytes\":100", record.AfterJson);
    }

    [Fact]
    public async Task Handle_WithoutOperatorStamp_RecordsNothing()
    {
        _limits.Seed(TenantStorageLimit.Create(_tenantId, "starter", 10_000, 10_000));

        await HandleAsync();

        TestDoubles.OperatorStamps.NoAudit(_bus.Published);
    }

    [Fact]
    public async Task Handle_WithoutQuotaRow_ReturnsNotProvisioned()
    {
        var result = await HandleAsync();

        Assert.Equal(QuotaErrors.NotProvisioned, result.Error);
        Assert.Equal(0, _unitOfWork.SaveChangesCallCount);
    }

    private Task<BuildingBlocks.Results.Result<RecalculateTenantQuotaResponse>> HandleAsync(
        PlatformOperatorStamp? stamp = null
    ) =>
        RecalculateTenantQuotaHandler.Handle(
            new RecalculateTenantQuotaCommand(_tenantId, Guid.NewGuid(), stamp),
            _limits,
            _reservations,
            _files,
            _audit,
            new FakeSystemClock(DateTime.UtcNow),
            _unitOfWork,
            _bus,
            CancellationToken.None
        );

    private FileObject Pending(long size)
    {
        var now = DateTime.UtcNow;
        var key = ObjectKey.Create($"tenants/{_tenantId:N}/tenant/documents/2026/{Guid.NewGuid():N}.pdf").Value;
        return FileObject
            .Register(
                Guid.NewGuid(),
                _tenantId,
                OwnerType.Tenant,
                null,
                FolderType.Documents,
                2026,
                key,
                "doc.pdf",
                "application/pdf",
                size,
                Guid.NewGuid(),
                now,
                now.AddHours(1)
            )
            .Value;
    }

    private FileObject Available(long size)
    {
        var file = Pending(size);
        file.MarkPendingScan(DateTime.UtcNow);
        file.MarkScanning();
        file.MarkAvailable(ChecksumSha256.Create(Sha256).Value, "application/pdf", DateTime.UtcNow);
        return file;
    }

    private FileObject Infected(long size)
    {
        var file = Pending(size);
        file.MarkPendingScan(DateTime.UtcNow);
        file.MarkScanning();
        file.MarkInfected("Eicar", "application/pdf", DateTime.UtcNow);
        return file;
    }
}
