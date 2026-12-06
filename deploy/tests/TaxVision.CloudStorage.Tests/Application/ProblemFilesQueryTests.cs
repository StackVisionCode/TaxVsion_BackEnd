using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using Microsoft.Extensions.Options;
using TaxVision.CloudStorage.Application.Administration;
using TaxVision.CloudStorage.Application.Configuration;
using TaxVision.CloudStorage.Application.Files.Commands;
using TaxVision.CloudStorage.Domain.Files;
using TaxVision.CloudStorage.Tests.TestDoubles;

namespace TaxVision.CloudStorage.Tests.Application;

/// <summary>
/// Archivos con problemas para la consola de plataforma: solo metadatos (id, estado, tamaño, fecha). Reescanear
/// ScanFailed o atascados y borrar temporales huérfanos llevan motivo y auditoría; los infectados no tienen acción.
/// </summary>
public sealed class ProblemFilesQueryTests
{
    private static readonly DateTime Now = new(2026, 12, 4, 12, 0, 0, DateTimeKind.Utc);
    private const string Reason = "Operator repair after scanner outage";

    private static readonly string[] ForbiddenFragments =
    [
        "Name",
        "Key",
        "Path",
        "Report",
        "Content",
        "Customer",
        "Owner",
        "Folder",
        "Checksum",
        "Url",
    ];

    [Theory]
    [InlineData(typeof(ProblemFilesResponse))]
    [InlineData(typeof(ProblemFilesSummary))]
    [InlineData(typeof(ProblemFileItem))]
    [InlineData(typeof(StagingOrphansPurgeReport))]
    public void Has_no_file_names(Type dto)
    {
        var leaks = dto.GetProperties()
            .Select(property => property.Name)
            .Where(name => ForbiddenFragments.Any(fragment => name.Contains(fragment, StringComparison.Ordinal)))
            .ToList();

        Assert.Empty(leaks);
    }

    [Fact]
    public async Task Lists_staging_orphans_without_the_object_key()
    {
        var tenantId = Guid.NewGuid();
        var orphan = new StagingOrphan(
            tenantId,
            Guid.NewGuid(),
            "mobile/vehicle-photos/x/y.webp",
            300,
            Now.AddDays(-2)
        );
        var reader = new FixedProblemFilesReader(new ProblemFileCounts(1, 10, 2, 20, 0, 0));

        var result = await ListProblemFilesHandler.Handle(
            new ListProblemFilesQuery(nameof(ProblemFileKind.StagingOrphan)),
            reader,
            new FixedStagingScanner([orphan]),
            Options.Create(new CloudStorageOptions()),
            new FakeSystemClock(Now),
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        Assert.Equal(1, result.Value.Summary.StagingOrphans);
        Assert.Equal(300, result.Value.Summary.StagingOrphanBytes);
        Assert.Equal(1, result.Value.Summary.Infected);
        var item = Assert.Single(result.Value.Items);
        Assert.Equal(orphan.FileId, item.FileId);
        Assert.Equal(tenantId, item.TenantId);
    }

    [Fact]
    public async Task Unknown_kind_is_rejected()
    {
        var result = await ListProblemFilesHandler.Handle(
            new ListProblemFilesQuery("Everything"),
            new FixedProblemFilesReader(new ProblemFileCounts(0, 0, 0, 0, 0, 0)),
            new FixedStagingScanner([]),
            Options.Create(new CloudStorageOptions()),
            new FakeSystemClock(Now),
            CancellationToken.None
        );

        Assert.True(result.IsFailure);
    }

    [Fact]
    public async Task Rescan_of_a_stuck_scan_requeues_it_and_records_the_operator()
    {
        var fixture = Fixture(file => Assert.True(file.MarkPendingScan(Now.AddHours(-5)).IsSuccess));
        fixture.Storage.Existing.Add((fixture.Options.TempBucket, fixture.File.ObjectKey));

        var result = await RescanAsync(fixture, Reason);

        Assert.True(result.IsSuccess);
        Assert.Equal(FileStatus.PendingScan, fixture.File.Status);
        Assert.Equal(Now, fixture.File.ScanQueuedAtUtc);
        Assert.Equal(0, fixture.File.ScanAttemptCount);
        Assert.Single(fixture.Bus.Published.OfType<ScanFileCommand>());
        var audit = OperatorStamps.SingleAudit(fixture.Bus.Published);
        Assert.Equal(Reason, audit.Reason);
    }

    [Fact]
    public async Task Rescan_of_a_recent_scan_is_rejected()
    {
        var fixture = Fixture(file => Assert.True(file.MarkPendingScan(Now.AddMinutes(-5)).IsSuccess));
        fixture.Storage.Existing.Add((fixture.Options.TempBucket, fixture.File.ObjectKey));

        var result = await RescanAsync(fixture, Reason);

        Assert.True(result.IsFailure);
        Assert.Empty(fixture.Bus.Published);
    }

    [Fact]
    public async Task Infected_files_stay_in_quarantine()
    {
        var fixture = Fixture(file =>
        {
            Assert.True(file.MarkPendingScan(Now.AddHours(-5)).IsSuccess);
            Assert.True(file.MarkScanning().IsSuccess);
            Assert.True(file.MarkInfected("Eicar", "application/pdf", Now.AddHours(-4)).IsSuccess);
        });

        var result = await RescanAsync(fixture, Reason);

        Assert.Equal(ProblemFileErrors.QuarantinedNoAction, result.Error);
        Assert.Equal(FileStatus.Infected, fixture.File.Status);
        Assert.Empty(fixture.Bus.Published);
    }

    [Fact]
    public async Task Rescan_requires_a_reason()
    {
        var fixture = Fixture(file => Assert.True(file.MarkPendingScan(Now.AddHours(-5)).IsSuccess));

        var result = await RescanAsync(fixture, "short");

        Assert.True(result.IsFailure);
        Assert.Equal(FileStatus.PendingScan, fixture.File.Status);
        Assert.Empty(fixture.Bus.Published);
    }

    [Fact]
    public async Task Purge_deletes_only_verified_orphans_and_records_the_operator()
    {
        var tenantId = Guid.NewGuid();
        var orphan = new StagingOrphan(
            tenantId,
            Guid.NewGuid(),
            "mobile/vehicle-photos/a/b.webp",
            300,
            Now.AddDays(-2)
        );
        var storage = new FakeObjectStorage();
        var bus = new FakeMessageBus();
        var options = new CloudStorageOptions();

        var result = await PurgeStagingOrphansHandler.Handle(
            new PurgeStagingOrphansCommand(Reason, [orphan.FileId, Guid.NewGuid()], OperatorStamps.Operator),
            new FixedStagingScanner([orphan]),
            storage,
            Options.Create(options),
            new FakeSystemClock(Now),
            bus,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        Assert.Equal(1, result.Value.Deleted);
        Assert.Equal(300, result.Value.DeletedBytes);
        Assert.Equal(1, result.Value.Skipped);
        Assert.Equal((options.TempBucket, orphan.ObjectKey), Assert.Single(storage.Deleted));
        Assert.Equal(Reason, OperatorStamps.SingleAudit(bus.Published).Reason);
    }

    [Fact]
    public async Task Purge_requires_a_reason()
    {
        var storage = new FakeObjectStorage();

        var result = await PurgeStagingOrphansHandler.Handle(
            new PurgeStagingOrphansCommand(null, null, OperatorStamps.Operator),
            new FixedStagingScanner([new StagingOrphan(Guid.NewGuid(), Guid.NewGuid(), "k", 1, Now.AddDays(-2))]),
            storage,
            Options.Create(new CloudStorageOptions()),
            new FakeSystemClock(Now),
            new FakeMessageBus(),
            CancellationToken.None
        );

        Assert.True(result.IsFailure);
        Assert.Empty(storage.Deleted);
    }

    private static Task<BuildingBlocks.Results.Result> RescanAsync(RepairFixture fixture, string reason) =>
        RescanProblemFileHandler.Handle(
            new RescanProblemFileCommand(
                fixture.File.TenantId,
                fixture.File.Id,
                Guid.NewGuid(),
                reason,
                OperatorStamps.Operator
            ),
            fixture.Files,
            fixture.Limits,
            fixture.Audit,
            fixture.Storage,
            Options.Create(fixture.Options),
            new FakeSystemClock(Now),
            fixture.UnitOfWork,
            fixture.Bus,
            CancellationToken.None
        );

    private static RepairFixture Fixture(Action<FileObject> arrange)
    {
        var tenantId = Guid.NewGuid();
        var createdAt = Now.AddDays(-1);
        var key = ObjectKey.Create($"tenants/{tenantId:N}/tenant/documents/2026/{Guid.NewGuid():N}.pdf").Value;
        var file = FileObject
            .Register(
                Guid.NewGuid(),
                tenantId,
                OwnerType.Tenant,
                null,
                FolderType.Documents,
                2026,
                key,
                "problem.pdf",
                "application/pdf",
                40,
                Guid.NewGuid(),
                createdAt,
                createdAt.AddHours(1)
            )
            .Value;
        arrange(file);
        var files = new FakeFileObjectRepository();
        files.Seed(file);
        var limits = new FakeStorageLimitRepository();
        limits.Seed(TaxVision.CloudStorage.Domain.Quotas.TenantStorageLimit.Create(tenantId, "starter", 1_000, 1_000));
        return new RepairFixture(
            file,
            files,
            limits,
            new FakeStorageAuditRepository(),
            new FakeObjectStorage(),
            new CloudStorageOptions(),
            new FakeUnitOfWork(),
            new FakeMessageBus()
        );
    }

    private sealed record RepairFixture(
        FileObject File,
        FakeFileObjectRepository Files,
        FakeStorageLimitRepository Limits,
        FakeStorageAuditRepository Audit,
        FakeObjectStorage Storage,
        CloudStorageOptions Options,
        FakeUnitOfWork UnitOfWork,
        FakeMessageBus Bus
    );

    private sealed class FixedProblemFilesReader(ProblemFileCounts counts) : IProblemFilesReader
    {
        public Task<ProblemFileCounts> CountAsync(Guid? tenantId, DateTime stuckBeforeUtc, CancellationToken ct) =>
            Task.FromResult(counts);

        public Task<IReadOnlyList<ProblemFileItem>> ListAsync(
            ProblemFileKind kind,
            Guid? tenantId,
            DateTime stuckBeforeUtc,
            int take,
            CancellationToken ct
        ) => Task.FromResult<IReadOnlyList<ProblemFileItem>>([]);
    }

    private sealed class FixedStagingScanner(IReadOnlyList<StagingOrphan> orphans) : IStagingOrphanScanner
    {
        public Task<IReadOnlyList<StagingOrphan>> ListAsync(DateTime olderThanUtc, int max, CancellationToken ct) =>
            Task.FromResult(orphans);
    }
}
