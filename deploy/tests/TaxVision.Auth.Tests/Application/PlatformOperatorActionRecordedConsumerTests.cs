using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Tenancy;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Platform.Consumers;
using TaxVision.Auth.Domain.Platform;

namespace TaxVision.Auth.Tests.Application;

public sealed class PlatformOperatorActionRecordedConsumerTests
{
    [Fact]
    public async Task Stores_entry()
    {
        var store = new InMemoryPlatformAuditStore();
        var unitOfWork = new CountingUnitOfWork();
        var evt = Event();

        await Handle(evt, store, unitOfWork);

        var entry = Assert.Single(store.Entries);
        Assert.Equal(evt.EventId, entry.EventId);
        Assert.Equal(PlatformTenant.Id, entry.TenantId);
        Assert.Equal(evt.OperatorUserId, entry.OperatorUserId);
        Assert.Equal("tenant.office.suspend", entry.Action);
        Assert.Equal(evt.TargetTenantId, entry.TargetTenantId);
        Assert.Equal(PlatformOperatorActionOutcomes.Succeeded, entry.Outcome);
        Assert.Equal("Customer asked to pause the office", entry.Reason);
        Assert.Equal("{\"status\":\"Active\"}", entry.BeforeJson);
        Assert.Equal("203.0.113.0/24", entry.IpMasked);
        Assert.Equal("Tenant", entry.SourceService);
        Assert.Equal(evt.OccurredOn, entry.OccurredAtUtc);
        Assert.Equal(1, unitOfWork.Saves);
    }

    [Fact]
    public async Task Skips_event_already_stored()
    {
        var store = new InMemoryPlatformAuditStore();
        var unitOfWork = new CountingUnitOfWork();
        var evt = Event();

        await Handle(evt, store, unitOfWork);
        await Handle(evt, store, unitOfWork);

        Assert.Single(store.Entries);
        Assert.Equal(1, unitOfWork.Saves);
    }

    [Fact]
    public async Task Ignores_event_from_an_office_tenant()
    {
        var store = new InMemoryPlatformAuditStore();
        var unitOfWork = new CountingUnitOfWork();

        await Handle(Event() with { TenantId = Guid.NewGuid() }, store, unitOfWork);

        Assert.Empty(store.Entries);
        Assert.Equal(0, unitOfWork.Saves);
    }

    private static Task Handle(
        PlatformOperatorActionRecordedIntegrationEvent evt,
        InMemoryPlatformAuditStore store,
        CountingUnitOfWork unitOfWork
    ) =>
        PlatformOperatorActionRecordedConsumer.Handle(
            evt,
            store,
            unitOfWork,
            NullLogger<PlatformAuditEntry>.Instance,
            CancellationToken.None
        );

    internal static PlatformOperatorActionRecordedIntegrationEvent Event() =>
        new()
        {
            TenantId = PlatformTenant.Id,
            OperatorUserId = Guid.NewGuid(),
            Action = "tenant.office.suspend",
            ResourceType = "Tenant",
            ResourceId = "tenant-1",
            TargetTenantId = Guid.NewGuid(),
            Outcome = PlatformOperatorActionOutcomes.Succeeded,
            Reason = "Customer asked to pause the office",
            TicketId = "SUP-1234",
            BeforeJson = "{\"status\":\"Active\"}",
            AfterJson = "{\"status\":\"Suspended\"}",
            IpMasked = "203.0.113.0/24",
            SourceService = "Tenant",
            CorrelationId = "corr-1",
        };

    private sealed class InMemoryPlatformAuditStore : IPlatformAuditStore
    {
        public List<PlatformAuditEntry> Entries { get; } = [];

        public Task<bool> ExistsAsync(Guid eventId, CancellationToken ct) =>
            Task.FromResult(Entries.Any(entry => entry.EventId == eventId));

        public void Add(PlatformAuditEntry entry) => Entries.Add(entry);

        public void Discard(PlatformAuditEntry entry) => Entries.Remove(entry);
    }

    private sealed class CountingUnitOfWork : IUnitOfWork
    {
        public int Saves { get; private set; }

        public Task<int> SaveChangesAsync(CancellationToken ct = default)
        {
            Saves++;
            return Task.FromResult(1);
        }
    }
}
