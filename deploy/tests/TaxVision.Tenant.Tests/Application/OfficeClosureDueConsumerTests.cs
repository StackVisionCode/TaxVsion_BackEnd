using BuildingBlocks.Common;
using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using BuildingBlocks.Persistence;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Tenant.Application.Tenants.Abstractions;
using TaxVision.Tenant.Application.Tenants.Consumers;
using TaxVision.Tenant.Domain.Enums;
using TenantEntity = TaxVision.Tenant.Domain.Tenant;

namespace TaxVision.Tenant.Tests.Application;

/// <summary>
/// CP-03 (D-12): al vencer la ventana de exportación de una oficina que canceló o no pagó, Tenant la cierra con el
/// cierre de siempre (retención y purga a los 12 meses). Repetido, no cambia nada.
/// </summary>
public sealed class OfficeClosureDueConsumerTests
{
    [Fact]
    public async Task Closes_the_office_and_schedules_the_purge()
    {
        var tenant = TenantEntity.Create("Acme Tax Office", "acme-tax", "UTC", DateTime.UtcNow).Value;
        var unitOfWork = new CountingUnitOfWork();

        await HandleAsync(tenant, unitOfWork);

        Assert.Equal(EnumTenantStatus.TenantStatus.Closed, tenant.Status);
        Assert.NotNull(tenant.ClosedAtUtc);
        Assert.Equal(tenant.ClosedAtUtc!.Value.AddMonths(12), tenant.PurgeScheduledAtUtc);
        Assert.Equal(TenantEntity.SubscriptionEndedReasonCode, tenant.StatusChanges.Single().ReasonCode);
        Assert.Equal(1, unitOfWork.Saves);
    }

    [Fact]
    public async Task A_replay_or_an_office_already_closed_changes_nothing()
    {
        var tenant = TenantEntity.Create("Acme Tax Office", "acme-tax", "UTC", DateTime.UtcNow).Value;
        await HandleAsync(tenant, new CountingUnitOfWork());
        var closedAt = tenant.ClosedAtUtc;
        var unitOfWork = new CountingUnitOfWork();

        await HandleAsync(tenant, unitOfWork);

        Assert.Equal(closedAt, tenant.ClosedAtUtc);
        Assert.Equal(0, unitOfWork.Saves);
    }

    private static Task HandleAsync(TenantEntity tenant, CountingUnitOfWork unitOfWork) =>
        OfficeClosureDueConsumer.Handle(
            new OfficeClosureDueIntegrationEvent
            {
                TenantId = tenant.Id,
                OfficeTenantId = tenant.Id,
                Cause = "NonPayment",
                ClosesAtUtc = DateTime.UtcNow,
            },
            new SingleTenantRepository(tenant),
            unitOfWork,
            new NoCorrelation(),
            NullLogger<TenantEntity>.Instance,
            CancellationToken.None
        );

    private sealed class SingleTenantRepository(TenantEntity tenant) : ITenantRepository
    {
        public Task<TenantEntity?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
            Task.FromResult(tenant.Id == id ? tenant : null);

        public Task AddAsync(TenantEntity entity, CancellationToken ct = default) => throw new NotSupportedException();

        public void Remove(TenantEntity entity) => throw new NotSupportedException();

        public Task<bool> SubDomainExistsAsync(string subdomain, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<Guid?> GetIdBySubDomainAsync(string subdomain, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<TenantEntity?> GetByOnboardingIdAsync(Guid onboardingId, CancellationToken ct = default) =>
            throw new NotSupportedException();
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

    private sealed class NoCorrelation : ICorrelationContext
    {
        public string CorrelationId => "test-correlation-id";

        public void Set(string correlationId) { }

        public IDisposable Push(string correlationId) => new Scope();

        private sealed class Scope : IDisposable
        {
            public void Dispose() { }
        }
    }
}
