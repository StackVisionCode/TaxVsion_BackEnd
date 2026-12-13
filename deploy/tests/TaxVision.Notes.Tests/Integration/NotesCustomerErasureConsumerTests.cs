using BuildingBlocks.CustomerVisibility;
using BuildingBlocks.Messaging.CustomerIntegrationEvents;
using BuildingBlocks.Tenancy;
using BuildingBlocks.Web.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Notes.Application.Purge;
using TaxVision.Notes.Domain.Notes;
using TaxVision.Notes.Domain.Projections;
using TaxVision.Notes.Domain.ValueObjects;
using TaxVision.Notes.Infrastructure.Persistence;
using TaxVision.Notes.Infrastructure.Purge;

namespace TaxVision.Notes.Tests.Integration;

/// <summary>PB-07: "Delete client" borra de verdad las notas del cliente; las de otros quedan. Oficina propia.</summary>
public sealed class NotesCustomerErasureConsumerTests : IAsyncLifetime
{
    private readonly Guid _tenantId = Guid.NewGuid();
    private readonly Guid _customerId = Guid.NewGuid();
    private readonly Guid _otherCustomerId = Guid.NewGuid();
    private readonly Guid _erasureId = Guid.NewGuid();

    public async Task InitializeAsync()
    {
        var nowUtc = DateTime.UtcNow;
        await using var db = NewContext();
        var note = NewNote(_customerId, "<p>Jane Doe, SSN 123-45-6789</p>", nowUtc);
        Assert.True(note.AttachFile(Guid.NewGuid(), "w2.pdf", "application/pdf", 10, nowUtc).IsSuccess);
        Assert.True(
            note.UpdateContent(NoteContent.Create("<p>Jane Doe edited</p>").Value, Guid.NewGuid(), nowUtc).IsSuccess
        );
        db.Notes.AddRange(
            note,
            NewNote(_customerId, "<p>second</p>", nowUtc),
            NewNote(_otherCustomerId, "<p>x</p>", nowUtc)
        );
        db.CustomerDirectoryEntries.Add(
            CustomerDirectoryEntry.Create(_tenantId, _customerId, "Jane Doe", CustomerDirectoryStatus.Active, nowUtc)
        );
        db.CustomerAssignmentProjections.Add(
            CustomerAssignmentProjection.Create(_tenantId, _customerId, Guid.NewGuid(), nowUtc)
        );
        await db.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        await using var db = NewContext();
        await new NotesTenantPurgeParticipant(db).PurgeAsync(_tenantId, default);
    }

    [Fact]
    public async Task Deletes_the_customer_notes_and_keeps_the_others()
    {
        var ack = await RunAsync(attempt: 1);

        Assert.NotNull(ack);
        Assert.Equal("Notes", ack.Service);
        Assert.Equal(_erasureId, ack.ErasureId);
        // 2 notas + 1 adjunto + 1 revisión + directorio + asignación.
        Assert.Equal(6, ack.DeletedRecords);

        await using var db = NewContext();
        var notes = await db.Notes.IgnoreQueryFilters().Where(n => n.TenantId == _tenantId).ToListAsync();
        var remaining = Assert.Single(notes);
        Assert.Equal(_otherCustomerId, remaining.Reference.TargetId);
        Assert.False(await db.CustomerDirectoryEntries.IgnoreQueryFilters().AnyAsync(e => e.CustomerId == _customerId));
        Assert.False(
            await db
                .CustomerAssignmentProjections.IgnoreQueryFilters()
                .AnyAsync(a => a.CustomerId == _customerId && a.UserId != Guid.Empty)
        );
    }

    [Fact]
    public async Task A_late_assignment_snapshot_does_not_bring_the_client_back()
    {
        await RunAsync(attempt: 1);

        await using (var db = NewContext())
            await CustomerAssignmentsProjectionConsumer.Handle(
                new CustomerAssignmentsChangedIntegrationEvent
                {
                    TenantId = _tenantId,
                    CustomerId = _customerId,
                    AssigneeUserIds = [Guid.NewGuid()],
                    Version = DateTime.UtcNow.AddDays(1),
                },
                new CustomerAssignmentProjectionStore(db),
                db,
                new CorrelationContext(),
                CancellationToken.None
            );

        await using var check = NewContext();
        Assert.False(
            await check
                .Set<CustomerAssignmentProjection>()
                .IgnoreQueryFilters()
                .AnyAsync(a => a.TenantId == _tenantId && a.CustomerId == _customerId && a.UserId != Guid.Empty)
        );
    }

    [Fact]
    public async Task Second_request_is_harmless()
    {
        await RunAsync(attempt: 1);

        var retry = await RunAsync(attempt: 2);

        Assert.NotNull(retry);
        Assert.Equal(0, retry.DeletedRecords);
    }

    [Fact]
    public async Task Platform_tenant_is_ignored()
    {
        await using var db = NewContext();
        var ack = await NotesCustomerErasureConsumer.Handle(
            Request(PlatformTenant.Id, 1),
            new NotesCustomerErasureParticipant(db),
            db,
            NullLogger<ICustomerErasureParticipant>.Instance,
            CancellationToken.None
        );

        Assert.Null(ack);
    }

    private async Task<CustomerErasureStepCompletedIntegrationEvent?> RunAsync(int attempt)
    {
        await using var db = NewContext();
        return await NotesCustomerErasureConsumer.Handle(
            Request(_tenantId, attempt),
            new NotesCustomerErasureParticipant(db),
            db,
            NullLogger<ICustomerErasureParticipant>.Instance,
            CancellationToken.None
        );
    }

    private CustomerErasureRequestedIntegrationEvent Request(Guid tenantId, int attempt) =>
        new()
        {
            TenantId = tenantId,
            CustomerId = _customerId,
            ErasureId = _erasureId,
            RequestedByUserId = Guid.NewGuid(),
            RequestedAtUtc = DateTime.UtcNow,
            Attempt = attempt,
        };

    private Note NewNote(Guid customerId, string html, DateTime nowUtc) =>
        Note.Create(
            _tenantId,
            Guid.NewGuid(),
            NoteContent.Create(html).Value,
            NoteReference.Create(NoteTargetType.Customer, customerId).Value,
            NoteVisibility.Team,
            null,
            nowUtc
        ).Value;

    private static NotesDbContext NewContext() =>
        new(
            new DbContextOptionsBuilder<NotesDbContext>()
                .UseSqlServer(NotesIntegrationDatabase.ConnectionString)
                .Options,
            new NoTenant()
        );

    private sealed class NoTenant : ITenantContext
    {
        public Guid TenantId => Guid.Empty;
        public bool HasTenant => false;

        public void SetTenant(Guid id) { }
    }
}
