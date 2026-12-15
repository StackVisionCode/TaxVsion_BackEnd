using BuildingBlocks.Common;
using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Tenancy;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Application.OfficeExports;
using TaxVision.Auth.Application.Subscriptions.Abstractions;
using TaxVision.Auth.Application.Subscriptions.IntegrationEvents;
using TaxVision.Auth.Domain.RefreshTokens;
using TaxVision.Auth.Domain.Sessions;
using TaxVision.Auth.Domain.Tenants;
using TaxVision.Auth.Domain.Users;
using Xunit;

namespace TaxVision.Auth.Tests.Application;

/// <summary>
/// V2-F5-L14 (GAP-13): Cancelled y Expired cortan el acceso igual que Suspended. Es la misma regla con la que
/// Subscription apaga los módulos (<c>SubscriptionAccess.GrantsAccess</c>).
/// </summary>
public sealed class SubscriptionAccessStateTests
{
    [Fact]
    public async Task Cancelled_subscription_blocks_access()
    {
        var (tenant, audit) = await HandleAsync("Cancelled");

        AssertBlockedLikeSuspended(tenant, audit, await HandleAsync("Suspended"));
    }

    [Fact]
    public async Task Expired_subscription_blocks_access()
    {
        var (tenant, audit) = await HandleAsync("Expired");

        AssertBlockedLikeSuspended(tenant, audit, await HandleAsync("Suspended"));
    }

    [Theory]
    [InlineData("Trialing")]
    [InlineData("Active")]
    [InlineData("PastDue")]
    public async Task Status_with_access_does_not_block(string status)
    {
        var (tenant, audit) = await HandleAsync(status);

        Assert.False(tenant.BillingAccessBlocked);
        Assert.Empty(audit.Logs);
    }

    private static void AssertBlockedLikeSuspended(
        Tenant tenant,
        FakeAuthAuditWriter audit,
        (Tenant Tenant, FakeAuthAuditWriter Audit) suspended
    )
    {
        Assert.True(tenant.BillingAccessBlocked);
        Assert.True(BillingAccessPolicy.IsBlockedForBilling(tenant, UserActorType.TenantEmployee));
        Assert.True(BillingAccessPolicy.IsBlockedForBilling(tenant, UserActorType.CustomerPortal));
        Assert.Equal(
            BillingAccessPolicy.IsBlockedForBilling(suspended.Tenant, UserActorType.TenantAdmin),
            BillingAccessPolicy.IsBlockedForBilling(tenant, UserActorType.TenantAdmin)
        );
        Assert.Equal(Assert.Single(suspended.Audit.Logs).Action, Assert.Single(audit.Logs).Action);
    }

    private static async Task<(Tenant Tenant, FakeAuthAuditWriter Audit)> HandleAsync(string status)
    {
        var tenant = Tenant.Register(Guid.NewGuid(), "Office", "office", TenantKind.Customer, "Etc/UTC").Value;
        var audit = new FakeAuthAuditWriter();

        await TenantSubscriptionAccessConsumer.Handle(
            new TenantSubscriptionStatusChangedIntegrationEvent
            {
                TenantId = tenant.Id,
                TenantSubscriptionId = Guid.NewGuid(),
                Status = status,
                PreviousStatus = "Active",
                Reason = nameof(SubscriptionChangeReason.CancellationRequested),
            },
            new SingleTenantRegistry(tenant),
            new SessionAccessCutoff(
                new TenantSessions(),
                new RecordingAccessTokenDenylist(),
                new RecordingSessionRevocationPublisher()
            ),
            audit,
            new QuietMetrics(),
            new QuietUnitOfWork(),
            new QuietCorrelation(),
            NullLogger<TenantSubscriptionStatusChangedIntegrationEvent>.Instance,
            new FakeMessageBus(),
            new OfficeExportWithdrawal(new InMemoryOfficeExportRepository(), new FakeAuthAuditWriter()),
            CancellationToken.None
        );

        return (tenant, audit);
    }

    private sealed class SingleTenantRegistry(Tenant tenant) : ITenantRegistry
    {
        public Task<Tenant?> GetByIdAsync(Guid tenantId, CancellationToken ct = default) =>
            Task.FromResult<Tenant?>(tenantId == tenant.Id ? tenant : null);

        public Task SetBillingBlockedAsync(Guid tenantId, bool blocked, string? reason, CancellationToken ct = default)
        {
            tenant.SetBillingAccess(blocked, reason);
            return Task.CompletedTask;
        }

        public Task UpsertCreatedAsync(
            Guid tenantId,
            string name,
            string subDomain,
            TenantKind kind,
            string defaultTimeZoneId,
            CancellationToken ct = default
        ) => throw new NotSupportedException();

        public Task SetActiveAsync(Guid tenantId, bool isActive, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }

    /// <summary>Solo lo que usa el corte por oficina; el resto no se llama.</summary>
    private sealed class TenantSessions : ISessionRepository
    {
        public Task<IReadOnlyList<UserSession>> GetActiveSessionsByTenantAsync(
            Guid tenantId,
            CancellationToken ct = default
        ) => Task.FromResult<IReadOnlyList<UserSession>>([]);

        public Task<int> RevokeAllForTenantAsync(Guid tenantId, string reason, CancellationToken ct = default) =>
            Task.FromResult(0);

        public Task AddSessionAsync(UserSession session, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<UserSession?> GetSessionByIdAsync(Guid sessionId, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<UserSession>> GetActiveSessionsByUserAsync(
            Guid userId,
            CancellationToken ct = default
        ) => throw new NotSupportedException();

        public Task AddTokenAsync(RefreshToken token, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<RefreshToken?> GetTokenByHashAsync(string tokenHash, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<int> RevokeSessionAsync(Guid sessionId, string reason, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<int> RevokeSurfaceTokensAsync(
            Guid sessionId,
            SessionSurface surface,
            string reason,
            CancellationToken ct = default
        ) => throw new NotSupportedException();

        public Task<bool> HasActiveChainAsync(Guid sessionId, SessionSurface surface, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<int> RevokeAllForUserAsync(
            Guid userId,
            string reason,
            Guid? exceptSessionId = null,
            CancellationToken ct = default
        ) => throw new NotSupportedException();
    }

    private sealed class QuietMetrics : ISubscriptionAccessMetrics
    {
        public void RecordAccessBlocked(string status) { }

        public void RecordAccessRestored() { }
    }

    private sealed class QuietUnitOfWork : IUnitOfWork
    {
        public Task<int> SaveChangesAsync(CancellationToken ct = default) => Task.FromResult(0);
    }

    private sealed class QuietCorrelation : ICorrelationContext
    {
        public string CorrelationId => "access-state";

        public void Set(string correlationId) { }

        public IDisposable Push(string correlationId) => new NoopScope();

        private sealed class NoopScope : IDisposable
        {
            public void Dispose() { }
        }
    }
}
