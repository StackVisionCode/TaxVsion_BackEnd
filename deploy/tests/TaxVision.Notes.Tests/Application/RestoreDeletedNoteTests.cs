using BuildingBlocks.Messaging.CloudStorageIntegrationEvents;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TaxVision.Notes.Application.Notes;
using TaxVision.Notes.Application.Notes.Abstractions;
using TaxVision.Notes.Application.Notes.Consumers;
using TaxVision.Notes.Application.Notes.Queries;
using TaxVision.Notes.Domain.Notes;
using TaxVision.Notes.Domain.ValueObjects;

namespace TaxVision.Notes.Tests.Application;

/// <summary>Recuperar un adjunto de la papelera trae de vuelta su nota borrada.</summary>
public sealed class RestoreDeletedNoteTests
{
    private static readonly Guid TenantId = Guid.NewGuid();
    private static readonly Guid Author = Guid.NewGuid();

    [Theory]
    [InlineData(NoteVisibility.Private, NoteVisibility.Private)]
    [InlineData(NoteVisibility.Team, NoteVisibility.Team)]
    [InlineData(NoteVisibility.ClientVisible, NoteVisibility.Team)]
    public async Task The_note_returns_and_the_client_never_sees_it_again_by_itself(
        NoteVisibility before,
        NoteVisibility after
    )
    {
        var repo = new FakeNoteRepository();
        var (note, fileId) = Seed(repo, before);
        Assert.True(note.SoftDelete(Author, DateTime.UtcNow).IsSuccess);
        var uow = new NoOpUnitOfWork();

        await RestoredAsync(repo, uow, TenantId, fileId);
        await RestoredAsync(repo, uow, TenantId, fileId);

        Assert.Equal((NoteStatus.Active, after), (note.Status, note.Visibility));
        Assert.Equal(1, uow.SaveCount);
    }

    [Fact]
    public async Task A_live_note_or_one_of_another_office_does_not_change()
    {
        var repo = new FakeNoteRepository();
        var (archived, archivedFile) = Seed(repo, NoteVisibility.ClientVisible);
        Assert.True(archived.Archive(Author, DateTime.UtcNow).IsSuccess);
        var (deleted, deletedFile) = Seed(repo, NoteVisibility.Team);
        Assert.True(deleted.SoftDelete(Author, DateTime.UtcNow).IsSuccess);
        var uow = new NoOpUnitOfWork();

        await RestoredAsync(repo, uow, TenantId, archivedFile);
        await RestoredAsync(repo, uow, Guid.NewGuid(), deletedFile);

        Assert.Equal((NoteStatus.Archived, NoteVisibility.ClientVisible), (archived.Status, archived.Visibility));
        Assert.Equal(NoteStatus.Deleted, deleted.Status);
        Assert.Equal(0, uow.SaveCount);
    }

    [Fact]
    public async Task The_restore_question_answers_only_with_deleted_notes()
    {
        var (live, deleted) = (Guid.NewGuid(), Guid.NewGuid());
        var repo = new FakeNoteRepository();
        repo.VisibleFiles.Add(Row(live));
        repo.DeletedFiles.Add(Row(deleted));

        var files = await GetVisibleNoteFilesHandler.Handle(
            new GetVisibleNoteFilesQuery(TenantId, Author, false, true, [live, deleted], ForRestore: true),
            repo,
            Options.Create(new NotesVisibilityOptions()),
            CancellationToken.None
        );

        Assert.Equal(deleted, Assert.Single(files).FileId);
    }

    private static NoteAttachmentFileRow Row(Guid fileId) =>
        new(
            fileId,
            Guid.NewGuid(),
            "Call Ana",
            NoteVisibility.Team,
            Author,
            NoteTargetType.Customer,
            Guid.NewGuid(),
            DateTime.UtcNow
        );

    private static Task RestoredAsync(FakeNoteRepository repo, NoOpUnitOfWork uow, Guid tenantId, Guid fileId) =>
        NotesFileScanResultConsumer.Handle(
            new FileRestoredIntegrationEvent
            {
                TenantId = tenantId,
                FileId = fileId,
                CreatedBy = Author,
            },
            repo,
            uow,
            new NoOpCorrelationContext(),
            NullLogger<Note>.Instance,
            TimeProvider.System,
            CancellationToken.None
        );

    private static (Note Note, Guid FileId) Seed(FakeNoteRepository repo, NoteVisibility visibility)
    {
        var note = Note.Create(
            TenantId,
            Author,
            NoteContent.Create("<p>Call Ana</p>").Value,
            NoteReference.Create(NoteTargetType.Customer, Guid.NewGuid()).Value,
            visibility,
            null,
            DateTime.UtcNow
        ).Value;
        var fileId = Guid.NewGuid();
        Assert.True(note.AttachFile(fileId, "w2.pdf", "application/pdf", 10, DateTime.UtcNow).IsSuccess);
        repo.Seed(note);
        return (note, fileId);
    }
}
