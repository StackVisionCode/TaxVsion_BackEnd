using BuildingBlocks.Messaging;
using BuildingBlocks.Tenancy;
using TaxVision.Tenant.Application.Platform;
using TaxVision.Tenant.Application.Tenants.Abstractions;
using TaxVision.Tenant.Application.Tenants.Commands;
using TaxVision.Tenant.Domain.Enums;
using TaxVision.Tenant.Tests.TestSupport;
using TenantEntity = TaxVision.Tenant.Domain.Tenant;

namespace TaxVision.Tenant.Tests.Application;

/// <summary>V2-F5-L01: el cambio desde la consola guarda historial, avisa con el código y audita con el motivo.</summary>
public sealed class ChangePlatformTenantStatusHandlerTests
{
    private const string Reason = "Chargeback investigation requested by billing.";
    private static readonly Guid Actor = Guid.Parse("0b6c1f3e-9a2d-4c5e-8f70-112233445566");

    [Fact]
    public async Task Records_history_reason_code_and_operator_audit()
    {
        var tenant = NewTenant();
        var bus = new RecordingMessageBus();
        var unitOfWork = new PublishOrderUnitOfWork(bus);

        var result = await ChangePlatformTenantStatusHandler.Handle(
            Command(tenant, OperatorStamps.Operator),
            new OneTenantRepository(tenant),
            unitOfWork,
            bus,
            TimeProvider.System,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        Assert.Equal("Suspended", result.Value.Status);
        Assert.Equal(tenant.Version, result.Value.Version);
        var change = Assert.Single(tenant.StatusChanges);
        Assert.Equal(Actor, change.ChangedByUserId);
        var notice =
            Assert.Single(TenantDomainEventReplay.Dispatch(tenant.DomainEvents)) as TenantStatusChangedIntegrationEvent;
        Assert.Equal("chargeback", notice!.ReasonCode);
        var audit = OperatorStamps.SingleAudit(bus.Published);
        Assert.Equal(TenantOperatorAudit.StatusChanged, audit.Action);
        Assert.Equal(Reason, audit.Reason);
        Assert.Equal("TCK-77", audit.TicketId);
        Assert.Equal([0], unitOfWork.PublishedAtSave);
    }

    [Fact]
    public async Task Platform_tenant_is_not_found()
    {
        var tenant = NewTenant();
        typeof(TenantEntity).GetProperty(nameof(TenantEntity.Kind))!.SetValue(tenant, TenantKind.Platform);
        var bus = new RecordingMessageBus();

        var result = await ChangePlatformTenantStatusHandler.Handle(
            Command(tenant, OperatorStamps.Operator),
            new OneTenantRepository(tenant),
            new CountingUnitOfWork(),
            bus,
            TimeProvider.System,
            CancellationToken.None
        );

        Assert.True(result.IsFailure);
        Assert.Equal("Tenant.NotFound", result.Error.Code);
        Assert.Empty(bus.Published);
    }

    private static ChangePlatformTenantStatusCommand Command(
        TenantEntity tenant,
        BuildingBlocks.Messaging.PlatformIntegrationEvents.PlatformOperatorStamp? stamp
    ) =>
        new(
            tenant.Id,
            EnumTenantStatus.TenantStatus.Suspended,
            Reason,
            "chargeback",
            "TCK-77",
            Actor,
            tenant.Version,
            stamp
        );

    private static TenantEntity NewTenant() =>
        TenantEntity.Create("Acme Tax", "acme-tax", "Etc/UTC", DateTime.UtcNow).Value;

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
