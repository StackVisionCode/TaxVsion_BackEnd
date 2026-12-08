using Microsoft.EntityFrameworkCore;
using TaxVision.CloudStorage.Application.Quotas;
using TaxVision.CloudStorage.Domain.Files;
using TaxVision.CloudStorage.Domain.Platform;
using TaxVision.CloudStorage.Domain.Quotas;
using TaxVision.CloudStorage.Infrastructure.Persistence.Repositories;

namespace TaxVision.CloudStorage.Tests.Integration;

/// <summary>Qué archivos en espera se intentan guardar, contra SQL real: solo los que caben, por prioridad.</summary>
[Collection(CloudStorageConcurrencyCollection.Name)]
public sealed class HeldFileReleaseIntegrationTests(CloudStorageConcurrencyFixture fixture) : IAsyncLifetime
{
    private static readonly DateTime Now = new(2026, 12, 7, 15, 0, 0, DateTimeKind.Utc);
    private readonly Guid _tenantId = Guid.NewGuid();

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await using var db = fixture.NewContext(_tenantId);
        await db.HeldFiles.IgnoreQueryFilters().ExecuteDeleteAsync();
        await db.StorageReservations.IgnoreQueryFilters().ExecuteDeleteAsync();
    }

    [Fact]
    public async Task Only_files_that_fit_are_listed_by_priority_then_age()
    {
        var video = Held("communication", FolderType.Recordings, 400, Now.AddDays(-3));
        var invoice = Held("documents", FolderType.Invoices, 400, Now.AddDays(-2));
        var sealedLate = Held("signature", FolderType.Signatures, 400, Now);
        var sealedEarly = Held("signature", FolderType.Signatures, 400, Now.AddDays(-1));
        var tooBig = Held("signature", FolderType.Signatures, 501, Now.AddDays(-9));
        await SeedAsync(_tenantId, max: 1_000, used: 500, video, invoice, sealedLate, sealedEarly, tooBig);

        var listed = await ListAsync();

        Assert.Equal([sealedEarly.Id, sealedLate.Id, invoice.Id, video.Id], listed.Select(h => h.FileId));
    }

    [Fact]
    public async Task A_held_file_only_needs_the_space_it_did_not_have_reserved()
    {
        var covered = Held("signature", FolderType.Signatures, 400, Now.AddDays(-2));
        covered.KeepReservation(400);
        var almost = Held("signature", FolderType.Signatures, 400, Now.AddDays(-1));
        almost.KeepReservation(300);
        var missing = Held("signature", FolderType.Signatures, 400, Now);
        missing.KeepReservation(299);
        await SeedAsync(_tenantId, max: 1_000, used: 900, covered, almost, missing);

        Assert.Equal([covered.Id, almost.Id], (await ListAsync()).Select(h => h.FileId));
        await using var db = fixture.NewContext(Guid.Empty);
        Assert.Equal(201, (await new HeldFileRepository(db).SummarizeAsync(_tenantId, default)).TotalBytes);
        Assert.Equal(999, await new StorageReservationRepository(db).SumReservedAsync(_tenantId, default));
    }

    [Fact]
    public async Task Only_open_reservations_past_their_date_expire()
    {
        var expired = StorageReservation.Open(_tenantId, Guid.NewGuid(), "signature", 10, Now.AddHours(-1));
        var confirmed = StorageReservation.Open(_tenantId, Guid.NewGuid(), "signature", 20, Now.AddHours(-1));
        confirmed.Confirm();
        var closed = StorageReservation.Open(_tenantId, Guid.NewGuid(), "signature", 40, Now.AddHours(-1));
        closed.Close(Now);
        await using (var db = fixture.NewContext(_tenantId))
        {
            db.StorageReservations.AddRange(expired, confirmed, closed);
            await db.SaveChangesAsync();
        }

        await using var read = fixture.NewContext(Guid.Empty);
        var repository = new StorageReservationRepository(read);
        Assert.Equal(
            new StorageReservationRef(_tenantId, expired.Id),
            Assert.Single(await repository.ListExpiredAsync(Now, 100, default), r => r.TenantId == _tenantId)
        );
        Assert.Equal(30, await repository.SumReservedAsync(_tenantId, default));
    }

    [Fact]
    public async Task A_full_or_suspended_office_does_not_hold_back_another()
    {
        var full = Guid.NewGuid();
        var suspended = Guid.NewGuid();
        await SeedAsync(full, max: 1_000, used: 1_000, Held("signature", FolderType.Signatures, 1, Now, full));
        await SeedAsync(suspended, max: 1_000, used: 0, Held("signature", FolderType.Signatures, 1, Now, suspended));
        await using (var db = fixture.NewContext(suspended))
        {
            (await db.StorageLimits.SingleAsync()).Suspend();
            await db.SaveChangesAsync();
        }
        var mine = Held("documents", FolderType.Invoices, 10, Now);
        await SeedAsync(_tenantId, max: 1_000, used: 0, mine);

        Assert.Equal(new HeldFileRef(_tenantId, mine.Id), Assert.Single(await ListAsync()));
    }

    [Fact]
    public async Task The_recording_total_counts_only_this_office_and_only_recordings()
    {
        var other = Guid.NewGuid();
        await SeedAsync(other, max: 1, used: 0, Held("communication", FolderType.Recordings, 70, Now, other));
        await SeedAsync(
            _tenantId,
            max: 1,
            used: 0,
            Held("communication", FolderType.Recordings, 10, Now),
            Held("communication", FolderType.RecordingTracks, 20, Now),
            Held("communication", FolderType.Transcripts, 30, Now),
            Held("signature", FolderType.Signatures, 900, Now)
        );

        await using var db = fixture.NewContext(Guid.Empty);
        Assert.Equal(60, await new HeldFileRepository(db).SumRecordingBytesAsync(_tenantId, default));
    }

    [Fact]
    public async Task The_query_lists_exactly_the_offices_the_review_would_act_on()
    {
        const long gb = 1024L * 1024 * 1024;
        var levels = new Dictionary<long, Guid>();
        foreach (var percent in new long[] { 79, 80, 95, 100 })
            await SeedAsync(levels[percent] = Guid.NewGuid(), 100 * gb, percent * gb);
        var almostNothingLeft = Guid.NewGuid();
        await SeedAsync(almostNothingLeft, 100 * gb, 100 * gb - StorageUsageLevel.FullMarginBytes);
        foreach (var tenant in levels.Values.Append(almostNothingLeft))
            await ReviewLevelAsync(tenant, used: 0);

        // Ya avisadas: nada que hacer hasta que bajen cinco puntos.
        Assert.Empty((await AlertsAsync(Now)).Intersect(levels.Values.Append(almostNothingLeft)));
        await ReviewLevelAsync(levels[95], used: -6 * gb, review: false);
        await ReviewLevelAsync(levels[80], used: -5 * gb, review: false);
        var changed = await AlertsAsync(Now);
        Assert.Contains(levels[95], changed);
        Assert.DoesNotContain(levels[80], changed);
    }

    [Fact]
    public async Task New_waiting_files_closing_the_notice_and_expiring_recordings_bring_an_office_to_review()
    {
        var waiting = Held("signature", FolderType.Signatures, 10, Now);
        await SeedAsync(_tenantId, max: 1_000, used: 0, waiting);
        Assert.Contains(_tenantId, await AlertsAsync(Now));

        await using (var db = fixture.NewContext(_tenantId))
        {
            (await db.HeldFiles.SingleAsync()).MarkNotified(Now);
            (await db.StorageLimits.SingleAsync()).MarkHeldFilesAnnounced(Now);
            await db.SaveChangesAsync();
        }
        Assert.DoesNotContain(_tenantId, await AlertsAsync(Now.AddHours(2)));

        await using (var db = fixture.NewContext(_tenantId))
        {
            db.HeldFiles.Add(Held("communication", FolderType.Recordings, 5, Now, expiresAtUtc: Now.AddDays(30)));
            await db.SaveChangesAsync();
        }
        Assert.DoesNotContain(_tenantId, await AlertsAsync(Now.AddMinutes(30)));
        Assert.Contains(_tenantId, await AlertsAsync(Now.AddHours(1)));

        await using (var db = fixture.NewContext(_tenantId))
            await db.HeldFiles.ExecuteDeleteAsync();
        Assert.Contains(_tenantId, await AlertsAsync(Now.AddMinutes(1)));
    }

    [Fact]
    public async Task Only_warned_recordings_past_their_date_are_listed_to_delete()
    {
        var warned = Held("communication", FolderType.Recordings, 5, Now, expiresAtUtc: Now.AddDays(30));
        warned.MarkExpiryNotified(Now.AddDays(23));
        var unwarned = Held("communication", FolderType.Recordings, 5, Now, expiresAtUtc: Now.AddDays(1));
        var forever = Held("signature", FolderType.Signatures, 5, Now.AddYears(-5));
        await SeedAsync(_tenantId, max: 1, used: 1, warned, unwarned, forever);

        await using var db = fixture.NewContext(Guid.Empty);
        var repository = new HeldFileRepository(db);
        Assert.Empty(await repository.ListExpiredAsync(Now.AddDays(29), 50, default));
        Assert.Equal(warned.Id, Assert.Single(await repository.ListExpiredAsync(Now.AddDays(30), 50, default)).FileId);
        var summary = await repository.SummarizeAsync(_tenantId, default);
        Assert.Equal((1, 0, 2, 15L), (summary.Signatures, summary.Documents, summary.Recordings, summary.TotalBytes));
    }

    [Fact]
    public async Task Two_replicas_cannot_announce_the_same_level()
    {
        await SeedAsync(_tenantId, max: 1_000, used: 850);
        await using var first = fixture.NewContext(_tenantId);
        await using var second = fixture.NewContext(_tenantId);
        Assert.Equal(80, (await first.StorageLimits.SingleAsync()).ReviewUsageLevel());
        Assert.Equal(80, (await second.StorageLimits.SingleAsync()).ReviewUsageLevel());

        await first.SaveChangesAsync();

        await Assert.ThrowsAsync<BuildingBlocks.Results.ConflictException>(() => second.SaveChangesAsync());
    }

    private async Task<IReadOnlyList<Guid>> AlertsAsync(DateTime at)
    {
        await using var db = fixture.NewContext(Guid.Empty);
        return await new HeldFileRepository(db).ListTenantsWithAlertsAsync(at, default);
    }

    /// <summary>Mueve el uso y revisa el nivel; la consulta debe listar la oficina justo cuando la revisión actúa.</summary>
    private async Task ReviewLevelAsync(Guid tenantId, long used, bool review = true)
    {
        await using var db = fixture.NewContext(tenantId);
        var limit = await db.StorageLimits.SingleAsync();
        if (used != 0)
            limit.ReleaseUsed(-used);
        if (review)
        {
            var listed = (await AlertsAsync(Now)).Contains(tenantId);
            Assert.Equal(listed, limit.ReviewUsageLevel() is not null);
        }
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task Existing_platform_settings_start_with_thirty_days_and_five_gigabytes()
    {
        await using var db = fixture.NewContext(Guid.Empty);

        var settings = await db.Set<StoragePlatformSettings>().AsNoTracking().SingleOrDefaultAsync();

        Assert.Equal(30, (settings ?? StoragePlatformSettings.Defaults()).HeldRecordingRetentionDays);
        Assert.Equal(5_368_709_120, (settings ?? StoragePlatformSettings.Defaults()).HeldRecordingMaxBytes);
    }

    private async Task<IReadOnlyList<HeldFileRef>> ListAsync()
    {
        await using var db = fixture.NewContext(Guid.Empty);
        return await new HeldFileRepository(db).ListReleasableAsync(50, default);
    }

    private async Task SeedAsync(Guid tenantId, long max, long used, params HeldFile[] held)
    {
        await using var db = fixture.NewContext(tenantId);
        var limit = TenantStorageLimit.Create(tenantId, "starter", max, max);
        limit.Commit(used);
        db.StorageLimits.Add(limit);
        db.HeldFiles.AddRange(held);
        await db.SaveChangesAsync();
    }

    private HeldFile Held(
        string service,
        FolderType folder,
        long size,
        DateTime at,
        Guid? tenantId = null,
        DateTime? expiresAtUtc = null
    ) =>
        HeldFile.Create(
            tenantId ?? _tenantId,
            Guid.NewGuid(),
            service,
            OwnerType.Tenant,
            null,
            folder,
            "result.pdf",
            "application/pdf",
            size,
            "{}",
            "StorageQuota.Exceeded",
            at,
            expiresAtUtc
        );
}
