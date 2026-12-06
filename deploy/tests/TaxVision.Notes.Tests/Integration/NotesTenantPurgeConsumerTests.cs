using BuildingBlocks.CustomerVisibility;
using BuildingBlocks.Messaging.TenantIntegrationEvents;
using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Notes.Application.Purge;
using TaxVision.Notes.Domain.Backfill;
using TaxVision.Notes.Domain.Notes;
using TaxVision.Notes.Domain.Permissions;
using TaxVision.Notes.Domain.Projections;
using TaxVision.Notes.Domain.RateLimiting;
using TaxVision.Notes.Domain.ValueObjects;
using TaxVision.Notes.Infrastructure.Persistence;
using TaxVision.Notes.Infrastructure.Purge;
using Wolverine;

namespace TaxVision.Notes.Tests.Integration;

/// <summary>V2-F5-L11: la purga borra solo la oficina pedida (dos oficinas en la base temporal) y acusa en cada pasada.</summary>
public sealed class NotesTenantPurgeConsumerTests : IAsyncLifetime
{
    // Por oficina: nota con 1 adjunto, 3 proyecciones de permisos/plan, directorio, backfill, retirado y asignación.
    private const int RowsPerTenant = 9;

    private readonly Guid _target = Guid.NewGuid();
    private readonly Guid _other = Guid.NewGuid();

    public async Task InitializeAsync()
    {
        await SeedAsync(_target);
        await SeedAsync(_other);
    }

    public async Task DisposeAsync()
    {
        await using var db = NewContext();
        foreach (var tenantId in new[] { _target, _other })
            await new NotesTenantPurgeParticipant(db).PurgeAsync(tenantId, default);
    }

    [Fact]
    public async Task Deletes_only_the_target_tenant()
    {
        var bus = new TestMessageContext();

        await RunAsync(_target, bus);

        Assert.Equal(0, await CountAsync(_target));
        Assert.Equal(RowsPerTenant, await CountAsync(_other));

        var ack = Assert.Single(Acks(bus));
        Assert.Equal("Notes", ack.Service);
        Assert.Equal(_target, ack.PurgedTenantId);
        Assert.Equal(RowsPerTenant, ack.DeletedRecords);
        Assert.Equal(0, ack.DeletedFiles);
        Assert.Empty(ack.RetainedLegalExceptions);
    }

    [Fact]
    public async Task Second_request_is_harmless()
    {
        await RunAsync(_target, new TestMessageContext());
        var bus = new TestMessageContext();

        await RunAsync(_target, bus, attempt: 2);

        var ack = Assert.Single(Acks(bus));
        Assert.Equal(0, ack.DeletedRecords);
        Assert.Equal(0, await CountAsync(_target));
        Assert.Equal(RowsPerTenant, await CountAsync(_other));
    }

    [Fact]
    public async Task Platform_tenant_is_never_purged()
    {
        var bus = new TestMessageContext();

        await RunAsync(PlatformTenant.Id, bus);

        Assert.Empty(Acks(bus));
        Assert.Equal(RowsPerTenant, await CountAsync(_target));
    }

    private static async Task RunAsync(Guid tenantId, TestMessageContext bus, int attempt = 1)
    {
        await using var db = NewContext();
        await NotesTenantPurgeConsumer.Handle(
            new TenantPurgeRequestedIntegrationEvent
            {
                TenantId = tenantId,
                PurgedTenantId = tenantId,
                PurgeRunId = Guid.NewGuid(),
                Attempt = attempt,
                ClosedAtUtc = DateTime.UtcNow.AddDays(-120),
                RequestedAtUtc = DateTime.UtcNow,
            },
            new NotesTenantPurgeParticipant(db),
            db,
            bus,
            NullLogger<ITenantPurgeParticipant>.Instance,
            CancellationToken.None
        );
    }

    private static IEnumerable<TenantPurgeStepCompletedIntegrationEvent> Acks(TestMessageContext bus) =>
        bus.Published.Select(m => m is Envelope e ? e.Message : m).OfType<TenantPurgeStepCompletedIntegrationEvent>();

    private static async Task SeedAsync(Guid tenantId)
    {
        var nowUtc = DateTime.UtcNow;
        var note = Note.Create(
            tenantId,
            Guid.NewGuid(),
            NoteContent.Create("<p>purge probe</p>").Value,
            NoteReference.Create(NoteTargetType.None, null).Value,
            NoteVisibility.Team,
            null,
            nowUtc
        ).Value;
        Assert.True(note.AttachFile(Guid.NewGuid(), "probe.pdf", "application/pdf", 10, nowUtc).IsSuccess);

        await using var db = NewContext();
        db.Notes.Add(note);
        db.UserPermissionsProjections.Add(
            UserPermissionsProjection.Create(tenantId, Guid.NewGuid(), 1, ["notes.read"], [])
        );
        db.RolePermissionsProjections.Add(
            RolePermissionsProjection.Create(tenantId, Guid.NewGuid(), "Staff", 1, ["notes.read"])
        );
        db.TenantPlanCodeProjections.Add(TenantPlanCodeProjection.Create(tenantId, "enterprise", 1));
        db.CustomerDirectoryEntries.Add(
            CustomerDirectoryEntry.Create(tenantId, Guid.NewGuid(), "Client", CustomerDirectoryStatus.Active, nowUtc)
        );
        db.TenantBackfillStates.Add(TenantBackfillState.Create(tenantId));
        db.OffboardedStaff.Add(OffboardedStaffProjection.Create(tenantId, Guid.NewGuid(), nowUtc));
        db.CustomerAssignmentProjections.Add(
            CustomerAssignmentProjection.Create(tenantId, Guid.NewGuid(), Guid.NewGuid(), nowUtc)
        );
        await db.SaveChangesAsync();
    }

    private static async Task<int> CountAsync(Guid tenantId)
    {
        await using var db = NewContext();
        var noteIds = db.Notes.IgnoreQueryFilters().Where(n => n.TenantId == tenantId).Select(n => n.Id);
        return await noteIds.CountAsync()
            + await db.NoteAttachments.CountAsync(a => noteIds.Contains(a.NoteId))
            + await db.UserPermissionsProjections.IgnoreQueryFilters().CountAsync(r => r.TenantId == tenantId)
            + await db.RolePermissionsProjections.IgnoreQueryFilters().CountAsync(r => r.TenantId == tenantId)
            + await db.TenantPlanCodeProjections.IgnoreQueryFilters().CountAsync(r => r.TenantId == tenantId)
            + await db.CustomerDirectoryEntries.IgnoreQueryFilters().CountAsync(r => r.TenantId == tenantId)
            + await db.TenantBackfillStates.IgnoreQueryFilters().CountAsync(r => r.TenantId == tenantId)
            + await db.OffboardedStaff.IgnoreQueryFilters().CountAsync(r => r.TenantId == tenantId)
            + await db.CustomerAssignmentProjections.IgnoreQueryFilters().CountAsync(r => r.TenantId == tenantId);
    }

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
