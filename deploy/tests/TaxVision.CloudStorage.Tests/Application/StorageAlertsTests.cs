using BuildingBlocks.Messaging.CloudStorageIntegrationEvents;
using TaxVision.CloudStorage.Application.Files.Commands;
using TaxVision.CloudStorage.Application.Quotas;
using TaxVision.CloudStorage.Domain.Files;
using TaxVision.CloudStorage.Domain.Quotas;

namespace TaxVision.CloudStorage.Tests.Application;

/// <summary>Avisos de espacio a la oficina: uno por nivel, lo que espera junto y nunca un borrado sin aviso.</summary>
public sealed class StorageAlertsTests
{
    private const long Gb = 1024L * 1024 * 1024;
    private static readonly DateTime Now = new(2026, 12, 7, 15, 0, 0, DateTimeKind.Utc);
    private readonly Guid _tenantId = Guid.NewGuid();
    private readonly FakeHeldFileRepository _held = new();
    private readonly FakeStorageLimitRepository _limits = new();
    private readonly FakeStorageAuditRepository _audit = new();
    private readonly FakeMessageBus _bus = new();

    [Theory]
    [InlineData(79, null)]
    [InlineData(80, 80)]
    [InlineData(94, 80)]
    [InlineData(95, 95)]
    [InlineData(100, 100)]
    public void Each_usage_percent_has_its_level(int percent, int? expected)
    {
        var limit = Limit(100 * Gb);
        limit.Commit(percent * Gb);

        Assert.Equal(expected, limit.ReviewUsageLevel());
    }

    [Fact]
    public void An_office_where_almost_nothing_fits_counts_as_full()
    {
        var limit = Limit(100 * Gb);
        limit.Commit(100 * Gb - StorageUsageLevel.FullMarginBytes);

        Assert.Equal(StorageUsageLevel.Full, limit.ReviewUsageLevel());
    }

    [Fact]
    public void A_level_is_announced_once_and_again_only_after_dropping_five_points()
    {
        var limit = Limit(100 * Gb);
        limit.Commit(96 * Gb);
        Assert.Equal(95, limit.ReviewUsageLevel());
        Assert.Null(limit.ReviewUsageLevel());

        limit.ReleaseUsed(5 * Gb);
        Assert.Null(limit.ReviewUsageLevel());
        limit.Commit(5 * Gb);
        Assert.Null(limit.ReviewUsageLevel());

        limit.ReleaseUsed(7 * Gb);
        Assert.Null(limit.ReviewUsageLevel());
        limit.Commit(7 * Gb);
        Assert.Equal(95, limit.ReviewUsageLevel());
    }

    [Fact]
    public void Reserved_space_counts_and_a_suspended_office_is_not_warned()
    {
        var limit = Limit(100 * Gb);
        limit.Commit(50 * Gb);
        Assert.True(limit.Reserve(31 * Gb).IsSuccess);
        limit.Suspend();
        Assert.Null(limit.ReviewUsageLevel());

        limit.ApplyPlan("pro", 100 * Gb, Gb);
        Assert.Equal(80, limit.ReviewUsageLevel());
    }

    [Fact]
    public async Task Waiting_files_are_announced_together_at_most_once_an_hour()
    {
        Seed(Limit(10 * Gb));
        Hold("signature", FolderType.Signatures, 10);
        Hold("documents", FolderType.Invoices, 20);
        Hold("communication", FolderType.Recordings, 30, Now.AddDays(30));

        await ReviewAsync(Now);
        Hold("signature", FolderType.Signatures, 40);
        await ReviewAsync(Now.AddMinutes(59));

        var first = Assert.Single(_bus.Published.OfType<HeldFilesWaitingIntegrationEvent>());
        Assert.Equal(
            (1, 1, 1, 60L),
            (first.SignatureCount, first.DocumentCount, first.RecordingCount, first.WaitingBytes)
        );

        await ReviewAsync(Now.AddMinutes(60));
        await ReviewAsync(Now.AddMinutes(180));

        var all = _bus.Published.OfType<HeldFilesWaitingIntegrationEvent>().ToList();
        Assert.Equal(2, all.Count);
        Assert.Equal((2, 100L), (all[1].SignatureCount, all[1].WaitingBytes));
    }

    [Fact]
    public async Task When_everything_was_saved_the_office_is_told_once()
    {
        var limit = Seed(Limit(10 * Gb));
        Hold("signature", FolderType.Signatures, 10);
        await ReviewAsync(Now);

        _held.Held.Clear();
        limit.CountHeldFileSaved();
        await ReviewAsync(Now.AddMinutes(2));
        await ReviewAsync(Now.AddMinutes(4));

        Assert.Equal(1, Assert.Single(_bus.Published.OfType<HeldFilesSavedIntegrationEvent>()).FileCount);
        Assert.Null(limit.HeldFilesNotifiedAtUtc);
    }

    [Fact]
    public async Task Files_that_were_deleted_instead_of_saved_bring_no_good_news()
    {
        Seed(Limit(10 * Gb));
        Hold("communication", FolderType.Recordings, 10, Now.AddDays(30));
        await ReviewAsync(Now);

        _held.Held.Clear();
        await ReviewAsync(Now.AddMinutes(2));

        Assert.Empty(_bus.Published.OfType<HeldFilesSavedIntegrationEvent>());
    }

    [Fact]
    public async Task A_recording_is_deleted_only_after_the_office_was_warned()
    {
        Seed(Limit(10 * Gb));
        var recording = Hold("communication", FolderType.Recordings, 10, Now.AddDays(30));

        await ReviewAsync(Now.AddDays(22));
        Assert.Empty(_bus.Published.OfType<HeldRecordingsExpiringIntegrationEvent>());

        await ReviewAsync(Now.AddDays(24));
        await ReviewAsync(Now.AddDays(25));
        var warning = Assert.Single(_bus.Published.OfType<HeldRecordingsExpiringIntegrationEvent>());
        Assert.Equal((1, Now.AddDays(30)), (warning.FileCount, warning.DeletesAtUtc));

        await ExpireAsync(recording.Id, Now.AddDays(29));
        Assert.Single(_held.Held);

        await ExpireAsync(recording.Id, Now.AddDays(30));
        Assert.Empty(_held.Held);
        var rejected = Assert.Single(_bus.Published.OfType<FileSaveRejectedIntegrationEvent>());
        Assert.Equal(
            (recording.Id, "communication", "Recordings", "StorageQuota.HeldFileExpired"),
            (rejected.FileId, rejected.RequestingService, rejected.FolderType, rejected.Reason)
        );
        Assert.Equal(recording.ObjectKey, Assert.Single(_bus.Published.OfType<DeleteHeldObjectCommand>()).ObjectKey);
        Assert.Equal("held.expire", Assert.Single(_audit.Logs).Action);
    }

    [Fact]
    public async Task A_late_warning_still_leaves_a_day_before_deleting()
    {
        Seed(Limit(10 * Gb));
        var recording = Hold("communication", FolderType.Recordings, 10, Now.AddDays(1));
        var late = Now.AddDays(5);

        await ExpireAsync(recording.Id, late);
        Assert.Single(_held.Held);

        await ReviewAsync(late);
        Assert.Equal(
            late.AddDays(1),
            Assert.Single(_bus.Published.OfType<HeldRecordingsExpiringIntegrationEvent>()).DeletesAtUtc
        );
        await ExpireAsync(recording.Id, late.AddHours(23));
        Assert.Single(_held.Held);
        await ExpireAsync(recording.Id, late.AddDays(1));
        Assert.Empty(_held.Held);
    }

    [Fact]
    public async Task Signed_documents_never_expire()
    {
        Seed(Limit(10 * Gb));
        var document = Hold("signature", FolderType.Signatures, 10);

        await ReviewAsync(Now.AddYears(5));
        await ExpireAsync(document.Id, Now.AddYears(6));

        Assert.Single(_held.Held);
        Assert.Empty(_bus.Published.OfType<HeldRecordingsExpiringIntegrationEvent>());
    }

    private Task ReviewAsync(DateTime at) =>
        ReviewStorageAlertsHandler.Handle(
            new ReviewStorageAlertsCommand(_tenantId),
            _limits,
            _held,
            new FakeSystemClock(at),
            new FakeUnitOfWork(),
            _bus,
            new FakeCorrelationContext(),
            default
        );

    private Task ExpireAsync(Guid fileId, DateTime at) =>
        ExpireHeldFileHandler.Handle(
            new ExpireHeldFileCommand(_tenantId, fileId),
            _held,
            _audit,
            new FakeSystemClock(at),
            new FakeUnitOfWork(),
            _bus,
            new FakeCorrelationContext(),
            default
        );

    private TenantStorageLimit Limit(long maxBytes) => TenantStorageLimit.Create(_tenantId, "starter", maxBytes, Gb);

    private TenantStorageLimit Seed(TenantStorageLimit limit)
    {
        _limits.Add(limit);
        return limit;
    }

    private HeldFile Hold(string service, FolderType folder, long size, DateTime? expiresAtUtc = null)
    {
        var held = HeldFile.Create(
            _tenantId,
            Guid.NewGuid(),
            service,
            OwnerType.Tenant,
            null,
            folder,
            "result.bin",
            "application/octet-stream",
            size,
            "{}",
            "StorageQuota.Exceeded",
            Now,
            expiresAtUtc
        );
        _held.Add(held);
        return held;
    }

    private sealed class FakeCorrelationContext : BuildingBlocks.Common.ICorrelationContext, IDisposable
    {
        public string CorrelationId => "corr-1";

        public void Set(string correlationId) { }

        public IDisposable Push(string correlationId) => this;

        public void Dispose() { }
    }
}
