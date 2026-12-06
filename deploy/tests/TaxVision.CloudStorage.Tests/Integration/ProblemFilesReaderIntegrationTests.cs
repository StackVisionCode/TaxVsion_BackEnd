using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TaxVision.CloudStorage.Application.Administration;
using TaxVision.CloudStorage.Application.Configuration;
using TaxVision.CloudStorage.Application.Files.Staging;
using TaxVision.CloudStorage.Domain.Files;
using TaxVision.CloudStorage.Infrastructure.Persistence;
using TaxVision.CloudStorage.Infrastructure.Persistence.Repositories;
using TaxVision.CloudStorage.Infrastructure.Storage;

namespace TaxVision.CloudStorage.Tests.Integration;

/// <summary>
/// Contra el SQL Server real: conteos y lista de infectados, ScanFailed y atascados; y huérfanos de la zona temporal
/// (el listado del bucket es falso, la comprobación contra Files es real).
/// </summary>
public sealed class ProblemFilesReaderIntegrationTests : IAsyncLifetime
{
    private readonly Guid _tenantId = Guid.NewGuid();
    private readonly DateTime _now = DateTime.UtcNow;
    private Guid _infected;
    private Guid _scanFailed;
    private Guid _stuck;

    public async Task InitializeAsync()
    {
        var infected = NewFile(_now.AddHours(-5));
        infected.MarkPendingScan(_now.AddHours(-5));
        infected.MarkScanning();
        infected.MarkInfected("Eicar", "application/pdf", _now.AddHours(-4));
        var scanFailed = NewFile(_now.AddHours(-5));
        scanFailed.MarkPendingScan(_now.AddHours(-5));
        scanFailed.MarkScanning();
        scanFailed.MarkScanFailed("scan error", _now.AddHours(-4), "scan_error");
        var stuck = NewFile(_now.AddHours(-5));
        stuck.MarkPendingScan(_now.AddHours(-5));
        var recent = NewFile(_now.AddMinutes(-10));
        recent.MarkPendingScan(_now.AddMinutes(-10));
        (_infected, _scanFailed, _stuck) = (infected.Id, scanFailed.Id, stuck.Id);

        await using var db = NewContext();
        db.Files.AddRange(infected, scanFailed, stuck, recent);
        await db.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        await using var db = NewContext();
        await db.Files.IgnoreQueryFilters().Where(f => f.TenantId == _tenantId).ExecuteDeleteAsync();
    }

    [Fact]
    public async Task Counts_and_lists_problem_files_of_the_tenant()
    {
        await using var db = NewContext();
        var reader = new ProblemFilesReader(db);
        var stuckBefore = _now.AddHours(-2);

        var counts = await reader.CountAsync(_tenantId, stuckBefore, CancellationToken.None);
        Assert.Equal(1, counts.Infected);
        Assert.Equal(1, counts.ScanFailed);
        Assert.Equal(1, counts.StuckScans);
        Assert.Equal(10, counts.StuckScanBytes);

        Assert.Equal(
            _infected,
            Assert.Single(await reader.ListAsync(ProblemFileKind.Infected, _tenantId, stuckBefore, 50, default)).FileId
        );
        Assert.Equal(
            _scanFailed,
            Assert
                .Single(await reader.ListAsync(ProblemFileKind.ScanFailed, _tenantId, stuckBefore, 50, default))
                .FileId
        );
        Assert.Equal(
            _stuck,
            Assert.Single(await reader.ListAsync(ProblemFileKind.StuckScan, _tenantId, stuckBefore, 50, default)).FileId
        );
    }

    [Fact]
    public async Task Staging_orphans_are_old_objects_without_a_file()
    {
        var target = Assert.Single(ServiceFileStaging.AllTargets);
        var orphanId = Guid.NewGuid();
        var entries = new[]
        {
            // Viejo y sin archivo: huérfano.
            new StoredObjectEntry(ServiceFileStaging.ObjectKeyFor(target, _tenantId, orphanId), 300, _now.AddDays(-2)),
            // Viejo pero con archivo registrado: no.
            new StoredObjectEntry(ServiceFileStaging.ObjectKeyFor(target, _tenantId, _stuck), 10, _now.AddDays(-2)),
            // Reciente: dentro del plazo.
            new StoredObjectEntry(
                ServiceFileStaging.ObjectKeyFor(target, _tenantId, Guid.NewGuid()),
                5,
                _now.AddMinutes(-5)
            ),
            // Clave que no es de la zona: se ignora.
            new StoredObjectEntry($"{target.Prefix}/not-a-key.webp", 5, _now.AddDays(-2)),
        };
        await using var db = NewContext();
        var scanner = new StagingOrphanScanner(new FixedLister(entries), db, Options.Create(new CloudStorageOptions()));

        var orphans = await scanner.ListAsync(_now.AddHours(-24), 1000, CancellationToken.None);

        var orphan = Assert.Single(orphans);
        Assert.Equal(orphanId, orphan.FileId);
        Assert.Equal(_tenantId, orphan.TenantId);
        Assert.Equal(300, orphan.SizeBytes);
    }

    private sealed class FixedLister(IReadOnlyList<StoredObjectEntry> entries) : IStagingObjectLister
    {
        public async IAsyncEnumerable<StoredObjectEntry> ListAsync(
            string bucket,
            string prefix,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct
        )
        {
            foreach (var entry in entries.Where(e => e.Key.StartsWith(prefix, StringComparison.Ordinal)))
                yield return entry;
            await Task.CompletedTask;
        }
    }

    private CloudStorageDbContext NewContext() =>
        new(
            new DbContextOptionsBuilder<CloudStorageDbContext>()
                .UseSqlServer(CloudStorageIntegrationDatabase.ConnectionString)
                .Options,
            new FixedTenant(_tenantId)
        );

    private sealed class FixedTenant(Guid tenantId) : ITenantContext
    {
        public Guid TenantId => tenantId;
        public bool HasTenant => true;

        public void SetTenant(Guid id) { }
    }

    private FileObject NewFile(DateTime createdAtUtc)
    {
        var id = Guid.NewGuid();
        var key = ObjectKey.Create($"tenants/{_tenantId:N}/tenant/documents/2026/{id:N}.pdf").Value;
        return FileObject
            .Register(
                id,
                _tenantId,
                OwnerType.Tenant,
                null,
                FolderType.Documents,
                2026,
                key,
                "problem.pdf",
                "application/pdf",
                10,
                Guid.NewGuid(),
                createdAtUtc,
                createdAtUtc.AddHours(1)
            )
            .Value;
    }
}
