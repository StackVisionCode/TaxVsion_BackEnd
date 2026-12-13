using BuildingBlocks.Messaging.CloudStorageIntegrationEvents;
using TaxVision.Notes.Application.Notes.Commands;
using TaxVision.Notes.Domain.Notes;
using TaxVision.Notes.Domain.ValueObjects;

namespace TaxVision.Notes.Tests.Application;

/// <summary>F2-06 (PB-03): borrar una nota de un cliente manda sus adjuntos a la papelera de CloudStorage.</summary>
public sealed class DeleteNoteAttachmentsTests
{
    private static readonly Guid TenantId = Guid.NewGuid();

    [Fact]
    public async Task Deleting_a_customer_note_asks_cloud_storage_to_delete_its_attachments()
    {
        var customerId = Guid.NewGuid();
        var (note, repo, author) = Seed(NoteTargetType.Customer, customerId);
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        Assert.True(note.AttachFile(first, "w2.pdf", "application/pdf", 10, DateTime.UtcNow).IsSuccess);
        Assert.True(note.AttachFile(second, "id.png", "image/png", 10, DateTime.UtcNow).IsSuccess);
        var bus = new FakeMessageBus();

        await DeleteAsync(note, repo, author, bus);

        var request = Assert.Single(bus.Published.OfType<FilesDeletionRequestedIntegrationEvent>());
        Assert.Equal(TenantId, request.TenantId);
        Assert.Equal(note.Id, request.SourceReferenceId);
        Assert.Equal([first, second], request.Files.Select(f => f.FileId));
        Assert.All(
            request.Files,
            f =>
            {
                Assert.Equal("Customer", f.ExpectedOwnerType);
                Assert.Equal(customerId, f.ExpectedOwnerId);
                Assert.Equal("Other", f.ExpectedFolderType);
            }
        );
        Assert.False(string.IsNullOrEmpty(request.CorrelationId));
    }

    [Fact]
    public async Task A_note_without_a_customer_sends_the_office_files_and_one_without_files_asks_nothing()
    {
        var (bare, bareRepo, bareAuthor) = Seed(NoteTargetType.Customer, Guid.NewGuid());
        var (office, officeRepo, officeAuthor) = Seed(NoteTargetType.None, null);
        var officeFile = Guid.NewGuid();
        Assert.True(office.AttachFile(officeFile, "a.pdf", "application/pdf", 10, DateTime.UtcNow).IsSuccess);
        var bus = new FakeMessageBus();

        await DeleteAsync(bare, bareRepo, bareAuthor, bus);
        await DeleteAsync(office, officeRepo, officeAuthor, bus);

        var target = Assert.Single(Assert.Single(bus.Published.OfType<FilesDeletionRequestedIntegrationEvent>()).Files);
        Assert.Equal(
            (officeFile, "Tenant", Guid.Empty),
            (target.FileId, target.ExpectedOwnerType, target.ExpectedOwnerId)
        );
    }

    private static Task DeleteAsync(Note note, FakeNoteRepository repo, Guid author, FakeMessageBus bus) =>
        DeleteNoteHandler.Handle(
            new DeleteNoteCommand(TenantId, note.Id, author, ActorHasViewAll: false),
            TestNoteReaders.For(repo),
            new NoOpUnitOfWork(),
            bus,
            new NoOpCorrelationContext(),
            TimeProvider.System,
            CancellationToken.None
        );

    private static (Note Note, FakeNoteRepository Repo, Guid Author) Seed(NoteTargetType type, Guid? targetId)
    {
        var author = Guid.NewGuid();
        var note = Note.Create(
            TenantId,
            author,
            NoteContent.Create("<p>note</p>").Value,
            NoteReference.Create(type, targetId).Value,
            NoteVisibility.Team,
            null,
            DateTime.UtcNow
        ).Value;
        var repo = new FakeNoteRepository();
        repo.Seed(note);
        return (note, repo, author);
    }
}
