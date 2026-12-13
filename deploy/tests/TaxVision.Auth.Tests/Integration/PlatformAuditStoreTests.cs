using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Auth.Application.Platform.Consumers;
using TaxVision.Auth.Domain.Platform;
using TaxVision.Auth.Infrastructure.Persistence;
using TaxVision.Auth.Infrastructure.Persistence.Repositories;
using TaxVision.Auth.Tests.Application;

namespace TaxVision.Auth.Tests.Integration;

/// <summary>V2-F2-L02: el almacén de auditoría de operadores guarda cada evento una vez y la base no deja tocarlo.</summary>
public sealed class PlatformAuditStoreTests
{
    [Fact]
    public async Task Same_event_twice_is_stored_once()
    {
        var evt = PlatformOperatorActionRecordedConsumerTests.Event();

        for (var i = 0; i < 2; i++)
        {
            await using var db = CreateContext();
            await PlatformOperatorActionRecordedConsumer.Handle(
                evt,
                new PlatformAuditStore(db),
                db,
                new FakeMessageBus(),
                NullLogger<PlatformAuditEntry>.Instance,
                CancellationToken.None
            );
        }

        await using var check = CreateContext();
        Assert.Equal(1, await check.PlatformAuditEntries.CountAsync(entry => entry.EventId == evt.EventId));

        // Tercera barrera: aunque se salte la comprobación previa, el índice único lo impide.
        await using var raw = CreateContext();
        raw.PlatformAuditEntries.Add(Entry(evt.EventId, DateTime.UtcNow));
        var conflict = await Assert.ThrowsAsync<ConflictException>(() => raw.SaveChangesAsync());
        Assert.Equal("Persistence.UniqueConstraint", conflict.Code);
    }

    [Fact]
    public async Task Update_is_rejected_by_the_database()
    {
        var eventId = await StoreAsync(DateTime.UtcNow);

        await using var db = CreateContext();
        await Assert.ThrowsAsync<SqlException>(() =>
            db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE PlatformAuditEntries SET Reason = 'Changed after the fact' WHERE EventId = {eventId}"
            )
        );
    }

    [Fact]
    public async Task Delete_of_recent_entry_is_rejected()
    {
        var eventId = await StoreAsync(DateTime.UtcNow.AddYears(-5));

        await using var db = CreateContext();
        await Assert.ThrowsAsync<SqlException>(() =>
            db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM PlatformAuditEntries WHERE EventId = {eventId}")
        );
        Assert.Equal(1, await db.PlatformAuditEntries.CountAsync(entry => entry.EventId == eventId));
    }

    [Fact]
    public async Task Delete_of_entry_older_than_six_years_is_allowed()
    {
        var eventId = await StoreAsync(DateTime.UtcNow.AddYears(-6).AddDays(-1));

        await using var db = CreateContext();
        await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM PlatformAuditEntries WHERE EventId = {eventId}");
        Assert.Equal(0, await db.PlatformAuditEntries.CountAsync(entry => entry.EventId == eventId));
    }

    private static async Task<Guid> StoreAsync(DateTime occurredAtUtc)
    {
        var eventId = Guid.NewGuid();
        await using var db = CreateContext();
        db.PlatformAuditEntries.Add(Entry(eventId, occurredAtUtc));
        await db.SaveChangesAsync();
        return eventId;
    }

    private static PlatformAuditEntry Entry(Guid eventId, DateTime occurredAtUtc) =>
        PlatformAuditEntry
            .Record(
                eventId,
                Guid.NewGuid(),
                "tenant.office.suspend",
                "Tenant",
                "tenant-1",
                Guid.NewGuid(),
                "Succeeded",
                "Customer asked to pause the office",
                null,
                null,
                null,
                false,
                null,
                "Tenant",
                null,
                occurredAtUtc,
                occurredAtUtc
            )
            .Value;

    private static AuthDbContext CreateContext() =>
        new(
            new DbContextOptionsBuilder<AuthDbContext>().UseSqlServer(AuthIntegrationDatabase.ConnectionString).Options,
            new PlatformTenantContext()
        );

    private sealed class PlatformTenantContext : ITenantContext
    {
        public Guid TenantId => PlatformTenant.Id;
        public bool HasTenant => true;

        public void SetTenant(Guid id) { }
    }
}
