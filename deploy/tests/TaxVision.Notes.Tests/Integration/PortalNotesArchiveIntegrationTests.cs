using Microsoft.Extensions.DependencyInjection;
using TaxVision.Notes.Application.Notes.Abstractions;
using TaxVision.Notes.Domain.Notes;
using TaxVision.Notes.Domain.ValueObjects;
using TaxVision.Notes.Infrastructure.Persistence;
using Xunit;

namespace TaxVision.Notes.Tests.Integration;

// F2-06 (PB-04): una nota visible para el cliente que se archiva deja de verse en el portal.
public sealed class PortalNotesArchiveIntegrationTests : IClassFixture<NotesApiFactory>
{
    private readonly NotesApiFactory factory;

    public PortalNotesArchiveIntegrationTests(NotesApiFactory factory) => this.factory = factory;

    [Fact]
    public async Task An_archived_note_is_no_longer_shown_in_the_portal()
    {
        var tenantId = Guid.NewGuid();
        var customerId = Guid.NewGuid();
        var author = Guid.NewGuid();
        var now = DateTime.UtcNow;
        var active = NewClientVisibleNote(tenantId, customerId, author, now);
        var archived = NewClientVisibleNote(tenantId, customerId, author, now);
        Assert.True(archived.Archive(author, now).IsSuccess);

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<NotesDbContext>();
            db.Notes.AddRange(active, archived);
            await db.SaveChangesAsync();
        }

        using var readScope = factory.Services.CreateScope();
        var notes = readScope.ServiceProvider.GetRequiredService<INoteRepository>();
        var page = await notes.ListClientVisibleAsync(tenantId, NoteTargetType.Customer, customerId, 1, 20);

        Assert.Equal([active.Id], page.Items.Select(n => n.Id));
    }

    private static Note NewClientVisibleNote(Guid tenantId, Guid customerId, Guid author, DateTime now) =>
        Note.Create(
            tenantId,
            author,
            NoteContent.Create("<p>For the client</p>").Value,
            NoteReference.Create(NoteTargetType.Customer, customerId).Value,
            NoteVisibility.ClientVisible,
            null,
            now
        ).Value;
}
