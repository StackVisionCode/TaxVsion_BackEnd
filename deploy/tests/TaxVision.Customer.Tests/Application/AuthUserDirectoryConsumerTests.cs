using BuildingBlocks.Messaging.AuthIntegrationEvents;
using BuildingBlocks.Tenancy;
using TaxVision.Customer.Application.Abstractions;
using TaxVision.Customer.Application.Employees.Consumers;
using TaxVision.Customer.Domain.Employees;

namespace TaxVision.Customer.Tests.Application;

/// <summary>V2-F1-L12 (DV2-14): los operadores de plataforma no entran al directorio de empleados de oficinas.</summary>
public sealed class AuthUserDirectoryConsumerTests
{
    private readonly RecordingDirectory _directory = new();
    private readonly CustomerFormCreationHarness.CountingUnitOfWork _unitOfWork = new();

    [Fact]
    public async Task Platform_users_are_not_projected()
    {
        var userId = Guid.NewGuid();

        await AuthUserDirectoryConsumer.Handle(
            Registered(PlatformTenant.Id, userId),
            _directory,
            _unitOfWork,
            new FixedCorrelationContext(),
            default
        );
        await AuthUserDirectoryConsumer.Handle(
            new UserDeactivatedIntegrationEvent
            {
                TenantId = PlatformTenant.Id,
                UserId = userId,
                Email = "op@example.com",
                ActorType = "PlatformAdmin",
            },
            _directory,
            _unitOfWork,
            new FixedCorrelationContext(),
            default
        );
        await AuthUserDirectoryConsumer.Handle(
            new UserReactivatedIntegrationEvent
            {
                TenantId = PlatformTenant.Id,
                UserId = userId,
                Email = "op@example.com",
                ActorType = "PlatformAdmin",
            },
            _directory,
            _unitOfWork,
            new FixedCorrelationContext(),
            default
        );

        Assert.Empty(_directory.Calls);
    }

    [Fact]
    public async Task Office_users_are_projected()
    {
        var tenantId = Guid.NewGuid();
        var userId = Guid.NewGuid();

        await AuthUserDirectoryConsumer.Handle(
            Registered(tenantId, userId),
            _directory,
            _unitOfWork,
            new FixedCorrelationContext(),
            default
        );

        Assert.Equal([$"upsert:{userId}:{tenantId}:TenantEmployee:True"], _directory.Calls);
    }

    private static UserRegisteredIntegrationEvent Registered(Guid tenantId, Guid userId) =>
        new()
        {
            TenantId = tenantId,
            UserId = userId,
            Email = "user@example.com",
            ActorType = tenantId == PlatformTenant.Id ? "PlatformAdmin" : "TenantEmployee",
            Name = "Ana",
            LastName = "Diaz",
        };

    private sealed class RecordingDirectory : ITenantEmployeeDirectoryRepository
    {
        public List<string> Calls { get; } = [];

        public Task<TenantEmployeeDirectoryEntry?> GetByUserIdAsync(Guid userId, CancellationToken ct = default) =>
            Task.FromResult<TenantEmployeeDirectoryEntry?>(null);

        public Task UpsertAsync(
            Guid userId,
            Guid tenantId,
            string actorType,
            bool isActive,
            CancellationToken ct = default
        ) => Record($"upsert:{userId}:{tenantId}:{actorType}:{isActive}");

        public Task MarkActiveAsync(Guid userId, CancellationToken ct = default) => Record($"active:{userId}");

        public Task MarkInactiveAsync(Guid userId, CancellationToken ct = default) => Record($"inactive:{userId}");

        public Task MarkOffboardedAsync(Guid userId, CancellationToken ct = default) => Record($"offboarded:{userId}");

        private Task Record(string call)
        {
            Calls.Add(call);
            return Task.CompletedTask;
        }
    }
}
