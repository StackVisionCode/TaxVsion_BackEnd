using BuildingBlocks.Messaging;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using TaxVision.Tenant.Application.Platform;
using TaxVision.Tenant.Application.Tenants.Abstractions;
using TaxVision.Tenant.Application.Tenants.Commands;
using TaxVision.Tenant.Tests.TestSupport;
using TenantEntity = TaxVision.Tenant.Domain.Tenant;

namespace TaxVision.Tenant.Tests.Application;

/// <summary>V2-F5-L09: cerrar y posponer la purga desde la consola guardan antes de auditar.</summary>
public sealed class CloseTenantHandlerTests
{
    private const string Reason = "The office asked to close its account.";
    private static readonly Guid Actor = Guid.Parse("0b6c1f3e-9a2d-4c5e-8f70-112233445566");
    private static readonly DateTimeOffset Now = new(2026, 12, 4, 15, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Close_records_history_window_in_the_notice_and_operator_audit()
    {
        var tenant = NewTenant();
        var bus = new RecordingMessageBus();
        var unitOfWork = new PublishOrderUnitOfWork(bus);

        var result = await CloseTenantHandler.Handle(
            new CloseTenantCommand(
                tenant.Id,
                Reason,
                "owner_request",
                "TCK-9",
                Actor,
                tenant.Version,
                OperatorStamps.Operator
            ),
            new OneTenantRepository(tenant),
            unitOfWork,
            bus,
            new FixedClock(Now),
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        Assert.Equal("Closed", result.Value.Status);
        Assert.Equal(Now.UtcDateTime.AddDays(90), result.Value.ExportWindowEndsAtUtc);
        Assert.Equal(Now.UtcDateTime.AddMonths(12), result.Value.PurgeScheduledAtUtc);
        Assert.Equal(Actor, Assert.Single(tenant.StatusChanges).ChangedByUserId);
        var notice = Assert.IsType<TenantStatusChangedIntegrationEvent>(
            Assert.Single(TenantDomainEventReplay.Dispatch(tenant.DomainEvents))
        );
        Assert.Equal(Now.UtcDateTime.AddDays(90), notice.ExportWindowEndsAtUtc);
        Assert.False(notice.IsActive);
        var audit = OperatorStamps.SingleAudit(bus.Published);
        Assert.Equal(TenantOperatorAudit.Closed, audit.Action);
        Assert.Equal(Reason, audit.Reason);
        Assert.Equal([0], unitOfWork.PublishedAtSave);
    }

    [Fact]
    public async Task Postpone_moves_the_purge_and_audits()
    {
        var tenant = NewTenant();
        tenant.Close(Reason, null, null, Actor, tenant.Version, Now.UtcDateTime);
        var bus = new RecordingMessageBus();
        var unitOfWork = new PublishOrderUnitOfWork(bus);
        var later = Now.UtcDateTime.AddMonths(24);

        var result = await PostponeTenantPurgeHandler.Handle(
            new PostponeTenantPurgeCommand(
                tenant.Id,
                later,
                "Legal hold requested by counsel.",
                Actor,
                tenant.Version,
                OperatorStamps.Operator
            ),
            new OneTenantRepository(tenant),
            unitOfWork,
            bus,
            new FixedClock(Now.AddDays(3)),
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        Assert.Equal(later, result.Value.PurgeScheduledAtUtc);
        var audit = OperatorStamps.SingleAudit(bus.Published);
        Assert.Equal(TenantOperatorAudit.PurgePostponed, audit.Action);
        Assert.Equal("Legal hold requested by counsel.", audit.Reason);
        Assert.Equal([0], unitOfWork.PublishedAtSave);
    }

    private static TenantEntity NewTenant() =>
        TenantEntity.Create("Acme Tax", "acme-tax", "Etc/UTC", Now.UtcDateTime.AddYears(-1)).Value;

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class OneTenantRepository(TenantEntity tenant) : ITenantRepository
    {
        public Task<TenantEntity?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
            Task.FromResult<TenantEntity?>(tenant.Id == id ? tenant : null);

        public Task AddAsync(TenantEntity entity, CancellationToken ct = default) => throw new NotSupportedException();

        public void Remove(TenantEntity entity) => throw new NotSupportedException();

        public Task<bool> SubDomainExistsAsync(string subdomain, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<Guid?> GetIdBySubDomainAsync(string subdomain, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<TenantEntity?> GetByOnboardingIdAsync(Guid onboardingId, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }
}
