using BuildingBlocks.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TaxVision.CloudStorage.Domain.Files;
using TaxVision.CloudStorage.Domain.Moderation;
using TaxVision.CloudStorage.Infrastructure.Persistence;
using TaxVision.CloudStorage.Infrastructure.Storage;
using TaxVision.CloudStorage.Tests.Domain;

namespace TaxVision.CloudStorage.Tests.Integration;

// CP-18 (D-41): el job retira la evidencia de moderación y los expedientes DMCA de más de 3 años; empieza en simulación.
public sealed class ModerationEvidenceRetentionJobTests : IAsyncLifetime
{
    private readonly Guid _tenant = Guid.NewGuid();
    private readonly DateTime _old = DateTime.UtcNow.AddDays(-1100);
    private readonly DateTime _recent = DateTime.UtcNow.AddDays(-30);
    private readonly string _connectionString = TemporaryDatabase.ConnectionStringFor(
        $"cst_evid_{Guid.NewGuid():N}"[..21]
    );
    private Guid _oldEvidence,
        _recentEvidence,
        _firmHold,
        _oldTakedown,
        _recentTakedown,
        _oldNotice,
        _recentNotice,
        _evidenceWithLiveCase,
        _recentCase,
        _evidenceWithOpenCase,
        _openCase,
        _alsoHeldByFirm;

    public async Task InitializeAsync()
    {
        await using var db = TemporaryDatabase.NewContext(_connectionString, _tenant);
        await db.Database.MigrateAsync();
        var oldEvidence = ModerationEvidenceRetirementTests.Rejected(at: _old, tenantId: _tenant);
        var recentEvidence = ModerationEvidenceRetirementTests.Rejected(at: _recent, tenantId: _tenant);
        var firmHold = ModerationEvidenceRetirementTests.Rejected(LegalHoldOrigin.Firm, _old, _tenant);
        var oldTakedown = ModerationEvidenceRetirementTests.TakenDown(_old, _tenant);
        var recentTakedown = ModerationEvidenceRetirementTests.TakenDown(_recent, _tenant);
        var oldNotice = ModerationEvidenceRetirementTests.Notice(oldTakedown, _old);
        var recentNotice = ModerationEvidenceRetirementTests.Notice(recentTakedown, _recent);
        // Decisión vieja, pero con un caso movido hace poco (p. ej. el reporte a NCMEC): se queda.
        var liveCase = ModerationEvidenceRetirementTests.Rejected(at: _old, tenantId: _tenant);
        var oldCase = ClosedCase(oldEvidence.Id, _old);
        var orphanCase = ClosedCase(Guid.NewGuid(), _old);
        var recentCase = ClosedCase(liveCase.Id, _recent);
        // PC-09: un caso sin cerrar no vence, aunque sea viejo.
        var withOpenCase = ModerationEvidenceRetirementTests.Rejected(at: _old, tenantId: _tenant);
        var openCase = Case(withOpenCase.Id, _old);
        // PC-09: la oficina también lo retenía.
        var alsoHeldByFirm = ModerationEvidenceRetirementTests.Rejected(LegalHoldOrigin.Firm, _old, _tenant);
        alsoHeldByFirm.HoldAsEvidence();
        db.ModerationCases.AddRange(oldCase, orphanCase, recentCase, openCase);
        db.Files.AddRange(oldEvidence, recentEvidence, firmHold, oldTakedown, recentTakedown, liveCase);
        db.Files.AddRange(withOpenCase, alsoHeldByFirm);
        (_evidenceWithOpenCase, _openCase, _alsoHeldByFirm) = (withOpenCase.Id, openCase.Id, alsoHeldByFirm.Id);
        db.DmcaNotices.AddRange(oldNotice, recentNotice);
        await db.SaveChangesAsync();
        (_oldEvidence, _recentEvidence, _firmHold) = (oldEvidence.Id, recentEvidence.Id, firmHold.Id);
        (_oldTakedown, _recentTakedown) = (oldTakedown.Id, recentTakedown.Id);
        (_evidenceWithLiveCase, _recentCase) = (liveCase.Id, recentCase.Id);
        (_oldNotice, _recentNotice) = (oldNotice.Id, recentNotice.Id);
    }

    public async Task DisposeAsync()
    {
        SqlConnection.ClearAllPools();
        await using var db = TemporaryDatabase.NewContext(_connectionString, Guid.Empty);
        await db.Database.EnsureDeletedAsync();
    }

    [Fact(Timeout = 120_000)]
    public async Task Evidence_and_dmca_notices_older_than_the_period_leave_after_the_dry_run()
    {
        var job = Job();

        var dryRun = await job.RunAsync(dryRun: true, CancellationToken.None);

        Assert.Equal((2, 1, 2), (dryRun.EvidenceFiles, dryRun.DmcaNotices, dryRun.ModerationCases));
        Assert.True((await FileAsync(_oldEvidence)).IsLegalHeld);
        Assert.Equal(2, await NoticeCountAsync());

        var real = await job.RunAsync(dryRun: false, CancellationToken.None);

        Assert.Equal((2, 1, 2), (real.EvidenceFiles, real.DmcaNotices, real.ModerationCases));
        foreach (var id in new[] { _oldEvidence, _oldTakedown })
        {
            var gone = await FileAsync(id);
            Assert.False(gone.IsLegalHeld);
            Assert.Equal(FileStatus.SoftDeleted, gone.Status);
        }
        foreach (
            var id in new[]
            {
                _recentEvidence,
                _firmHold,
                _recentTakedown,
                _evidenceWithLiveCase,
                _evidenceWithOpenCase,
                _alsoHeldByFirm,
            }
        )
            Assert.True((await FileAsync(id)).IsLegalHeld);
        Assert.Equal(LegalHoldOrigin.Firm, (await FileAsync(_alsoHeldByFirm)).LegalHoldOrigin);
        await using var db = TemporaryDatabase.NewContext(_connectionString, _tenant);
        Assert.Equal([_recentNotice], await db.DmcaNotices.IgnoreQueryFilters().Select(n => n.Id).ToListAsync());
        Assert.NotEqual(_oldNotice, _recentNotice);
        Assert.Equal(
            new[] { _recentCase, _openCase }.Order(),
            (await db.ModerationCases.IgnoreQueryFilters().Select(c => c.Id).ToListAsync()).Order()
        );
    }

    private ModerationCase Case(Guid fileId, DateTime at) =>
        ModerationCase.Open(_tenant, fileId, "SUP-1", Guid.NewGuid(), at).Value;

    private ModerationCase ClosedCase(Guid fileId, DateTime at)
    {
        var item = Case(fileId, at);
        item.CloseWithoutReport(at);
        return item;
    }

    private async Task<FileObject> FileAsync(Guid id)
    {
        await using var db = TemporaryDatabase.NewContext(_connectionString, _tenant);
        return await db.Files.IgnoreQueryFilters().AsNoTracking().SingleAsync(f => f.Id == id);
    }

    private async Task<int> NoticeCountAsync()
    {
        await using var db = TemporaryDatabase.NewContext(_connectionString, _tenant);
        return await db.DmcaNotices.IgnoreQueryFilters().CountAsync();
    }

    private ModerationEvidenceRetentionJob Job()
    {
        var services = new ServiceCollection();
        services.AddScoped(_ => TemporaryDatabase.NewContext(_connectionString, Guid.Empty));
        services.AddScoped<IUnitOfWork>(provider => provider.GetRequiredService<CloudStorageDbContext>());
        services.Configure<ModerationEvidenceRetentionOptions>(_ => { });
        var provider = services.BuildServiceProvider();
        return new ModerationEvidenceRetentionJob(
            provider.GetRequiredService<IServiceScopeFactory>(),
            provider.GetRequiredService<IOptionsMonitor<ModerationEvidenceRetentionOptions>>(),
            NullLogger<ModerationEvidenceRetentionJob>.Instance
        );
    }
}
