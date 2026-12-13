using BuildingBlocks.Contracts.Files;
using BuildingBlocks.Messaging.CloudStorageIntegrationEvents;
using BuildingBlocks.Results;
using Microsoft.EntityFrameworkCore;
using TaxVision.CloudStorage.Application.Abstractions;
using TaxVision.CloudStorage.Application.Files;
using TaxVision.CloudStorage.Application.Files.RecycleBin;
using TaxVision.CloudStorage.Application.Library;
using TaxVision.CloudStorage.Domain.Files;
using TaxVision.CloudStorage.Infrastructure.Persistence;
using TaxVision.CloudStorage.Infrastructure.Persistence.Repositories;
using TaxVision.CloudStorage.Tests.Application.Library;

namespace TaxVision.CloudStorage.Tests.Application;

/// <summary>Los adjuntos de una nota borrada se listan y se recuperan solo para quien Notes confirma.</summary>
public sealed class NoteAttachmentRecycleBinTests
{
    private static readonly Guid Tenant = OwnerMediatedFiles.Tenant;
    private static readonly DateTime Now = DateTime.UtcNow;

    private sealed class TenantContext : BuildingBlocks.Tenancy.ITenantContext
    {
        public Guid TenantId => Tenant;
        public bool HasTenant => true;

        public void SetTenant(Guid tenantId) { }
    }

    [Fact]
    public async Task The_bin_lists_only_the_attachments_notes_confirms()
    {
        var mine = DeletedNoteFile(Guid.NewGuid(), Now);
        var hidden = DeletedNoteFile(Guid.NewGuid(), Now);
        var owners = new FakeFileOwnerVisibilityClient().Confirm(mine.Id);
        await using var db = await SeedAsync(mine, hidden);

        var item = Assert.Single(await BinAsync(db, owners));

        Assert.Equal((mine.Id, true), (item.Id, item.FromDeletedNote));
        var call = Assert.Single(owners.Calls);
        Assert.Equal((FileOwnerService.Notes, FileVisibilityPurposes.Restore), (call.Owner, call.Purpose));
    }

    [Fact]
    public async Task If_notes_does_not_answer_the_rest_of_the_bin_is_still_listed()
    {
        var document = OwnerMediatedFiles.Create(OwnerType.Customer, FolderType.Documents, available: true);
        Assert.True(document.SoftDelete(Now, TimeSpan.FromDays(30)).IsSuccess);
        await using var db = await SeedAsync(document, DeletedNoteFile(Guid.NewGuid(), Now));

        var item = Assert.Single(await BinAsync(db, new FakeFileOwnerVisibilityClient().Down(FileOwnerService.Notes)));

        Assert.Equal((document.Id, false), (item.Id, item.FromDeletedNote));
    }

    [Fact]
    public async Task Restoring_one_brings_back_every_attachment_of_the_note()
    {
        var noteId = Guid.NewGuid();
        var first = DeletedNoteFile(noteId, Now);
        var second = DeletedNoteFile(noteId, Now);
        var other = DeletedNoteFile(Guid.NewGuid(), Now);
        var bus = new FakeMessageBus();
        await using var db = await SeedAsync(first, second, other);

        var result = await RestoreAsync(db, first.Id, new FakeFileOwnerVisibilityClient().Confirm(first.Id), bus);

        Assert.True(result.IsSuccess);
        Assert.Equal(first.Id, result.Value.Id);
        Assert.Equal(
            new[] { first.Id, second.Id }.Order(),
            bus.Published.OfType<FileRestoredIntegrationEvent>().Select(e => e.FileId).Order()
        );
        var trashed = db.Files.Local.Where(f => f.Status == FileStatus.SoftDeleted).Select(f => f.Id);
        Assert.DoesNotContain(first.Id, trashed);
        Assert.DoesNotContain(second.Id, trashed);
    }

    [Fact]
    public async Task Without_confirmation_it_does_not_exist()
    {
        var file = DeletedNoteFile(Guid.NewGuid(), Now);
        var bus = new FakeMessageBus();
        await using var db = await SeedAsync(file);

        var result = await RestoreAsync(db, file.Id, new FakeFileOwnerVisibilityClient(), bus);

        Assert.Equal(FileErrors.NotFound, result.Error);
        Assert.Empty(bus.Published);
    }

    [Fact]
    public async Task If_notes_does_not_answer_the_restore_can_be_retried()
    {
        var file = DeletedNoteFile(Guid.NewGuid(), Now);
        await using var db = await SeedAsync(file);

        var result = await RestoreAsync(
            db,
            file.Id,
            new FakeFileOwnerVisibilityClient().Down(FileOwnerService.Notes),
            new FakeMessageBus()
        );

        Assert.Equal(LibraryErrors.SourceUnavailable, result.Error);
    }

    [Fact]
    public async Task A_note_of_an_unassigned_customer_is_neither_listed_nor_restored()
    {
        var file = DeletedNoteFile(Guid.NewGuid(), Now);
        var owners = new FakeFileOwnerVisibilityClient().Confirm(file.Id);
        var scope = Person() with { BypassAssignmentFilter = false };
        await using var db = await SeedAsync(file);

        Assert.Empty(await BinAsync(db, owners, scope));
        var result = await RestoreAsync(db, file.Id, owners, new FakeMessageBus(), scope);

        Assert.Equal(FileErrors.NotFound, result.Error);
        Assert.Empty(owners.Calls);
    }

    private static StorageActorScope Person() => new(false, null) { TenantId = Tenant, HidesOwnerMediated = true };

    private static FileObject DeletedNoteFile(Guid noteId, DateTime now)
    {
        var file = OwnerMediatedFiles.Create(OwnerType.Customer, FolderType.Other, available: true, createdAtUtc: now);
        var source = FileSourceDeclaration.Create("notes", "note", noteId, "attachment", file.OwnerId).Value;
        Assert.True(file.DeclareSource(source, now).IsSuccess);
        Assert.True(file.SoftDelete(now, TimeSpan.FromDays(30)).IsSuccess);
        return file;
    }

    private static Task<IReadOnlyList<RecycleBinItemResponse>> BinAsync(
        CloudStorageDbContext db,
        FakeFileOwnerVisibilityClient owners,
        StorageActorScope? scope = null
    ) =>
        GetRecycleBinHandler.Handle(
            new GetRecycleBinQuery(Tenant, scope ?? Person(), 0, 50),
            new FileObjectRepository(db),
            new FolderRepository(db),
            owners,
            CancellationToken.None
        );

    private static Task<Result<FileResponse>> RestoreAsync(
        CloudStorageDbContext db,
        Guid fileId,
        FakeFileOwnerVisibilityClient owners,
        FakeMessageBus bus,
        StorageActorScope? scope = null
    ) =>
        RestoreFileHandler.Handle(
            new RestoreFileCommand(Tenant, Guid.NewGuid(), scope ?? Person(), fileId, new(null, null, "corr-1")),
            new FileObjectRepository(db),
            owners,
            new FakeStorageAuditRepository(),
            new FakeSystemClock(Now),
            new FakeUnitOfWork(),
            bus,
            CancellationToken.None
        );

    private static async Task<CloudStorageDbContext> SeedAsync(params FileObject[] files)
    {
        var db = new CloudStorageDbContext(
            new DbContextOptionsBuilder<CloudStorageDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options,
            new TenantContext()
        );
        db.Files.AddRange(files);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        return db;
    }
}
