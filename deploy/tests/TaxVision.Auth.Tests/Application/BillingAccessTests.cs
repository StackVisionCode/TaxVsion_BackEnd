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

public sealed class BillingAccessTests
{
    [Fact]
    public void Blocked_tenant_blocks_employees_and_clients_but_not_admins()
    {
        var tenant = BuildTenant(blocked: true);

        Assert.True(BillingAccessPolicy.IsBlockedForBilling(tenant, UserActorType.TenantEmployee));
        Assert.True(BillingAccessPolicy.IsBlockedForBilling(tenant, UserActorType.CustomerPortal));
        Assert.False(BillingAccessPolicy.IsBlockedForBilling(tenant, UserActorType.TenantAdmin));
        Assert.False(BillingAccessPolicy.IsBlockedForBilling(tenant, UserActorType.PlatformAdmin));
    }

    [Fact]
    public void Unblocked_tenant_never_blocks()
    {
        var tenant = BuildTenant(blocked: false);

        Assert.False(BillingAccessPolicy.IsBlockedForBilling(tenant, UserActorType.TenantEmployee));
        Assert.False(BillingAccessPolicy.IsBlockedForBilling(tenant, UserActorType.CustomerPortal));
    }

    [Fact]
    public async Task Expired_status_blocks_access_and_revokes_all_sessions()
    {
        var tenantId = Guid.NewGuid();
        var tenants = new RecordingTenantRegistry();
        var sessions = new RecordingSessionRepository();
        var audit = new FakeAuthAuditWriter();
        var metrics = new FakeSubscriptionAccessMetrics();

        await TenantSubscriptionAccessConsumer.Handle(
            StatusEvent(tenantId, "Expired"),
            tenants,
            new SessionAccessCutoff(sessions, new QuietDenylist(), new QuietSessionRevocationPublisher()),
            audit,
            metrics,
            new FakeUnitOfWork(),
            new FakeCorrelationContext(),
            NullLogger<TenantSubscriptionStatusChangedIntegrationEvent>.Instance,
            new FakeMessageBus(),
            new OfficeExportWithdrawal(new InMemoryOfficeExportRepository(), new FakeAuthAuditWriter()),
            CancellationToken.None
        );

        Assert.True(tenants.Blocked);
        Assert.Equal("Expired", tenants.Reason);
        Assert.Equal("subscription_lapsed", sessions.RevokedReason);
        Assert.Equal("auth.subscription.access_blocked", Assert.Single(audit.Logs).Action);
        Assert.Equal("Expired", Assert.Single(metrics.Blocked));
    }

    [Fact]
    public async Task Active_status_restores_access_without_revoking()
    {
        var tenantId = Guid.NewGuid();
        var tenants = new RecordingTenantRegistry();
        var sessions = new RecordingSessionRepository();

        await TenantSubscriptionAccessConsumer.Handle(
            StatusEvent(tenantId, "Active"),
            tenants,
            new SessionAccessCutoff(sessions, new QuietDenylist(), new QuietSessionRevocationPublisher()),
            new FakeAuthAuditWriter(),
            new FakeSubscriptionAccessMetrics(),
            new FakeUnitOfWork(),
            new FakeCorrelationContext(),
            NullLogger<TenantSubscriptionStatusChangedIntegrationEvent>.Instance,
            new FakeMessageBus(),
            new OfficeExportWithdrawal(new InMemoryOfficeExportRepository(), new FakeAuthAuditWriter()),
            CancellationToken.None
        );

        Assert.False(tenants.Blocked);
        Assert.Null(sessions.RevokedReason);
    }

    [Fact]
    public async Task Reannounced_block_writes_no_audit_and_revokes_nothing()
    {
        var tenants = new RecordingTenantRegistry { Current = BuildTenant(blocked: true) };
        var sessions = new RecordingSessionRepository();
        var audit = new FakeAuthAuditWriter();
        var metrics = new FakeSubscriptionAccessMetrics();

        await HandleAsync(StatusEvent(tenants.Current.Id, "Expired"), tenants, sessions, audit, metrics);

        Assert.Empty(audit.Logs);
        Assert.Null(sessions.RevokedReason);
        Assert.Empty(metrics.Blocked);
    }

    [Fact]
    public async Task Reannounced_active_writes_no_audit()
    {
        var tenants = new RecordingTenantRegistry { Current = BuildTenant(blocked: false) };
        var audit = new FakeAuthAuditWriter();
        var metrics = new FakeSubscriptionAccessMetrics();

        await HandleAsync(
            StatusEvent(tenants.Current.Id, "Active"),
            tenants,
            new RecordingSessionRepository(),
            audit,
            metrics
        );

        Assert.Empty(audit.Logs);
        Assert.Equal(0, metrics.Restored);
    }

    [Fact]
    public async Task Block_that_changes_the_value_audits_and_revokes()
    {
        var tenants = new RecordingTenantRegistry { Current = BuildTenant(blocked: false) };
        var sessions = new RecordingSessionRepository();
        var audit = new FakeAuthAuditWriter();

        await HandleAsync(
            StatusEvent(tenants.Current.Id, "Suspended"),
            tenants,
            sessions,
            audit,
            new FakeSubscriptionAccessMetrics()
        );

        Assert.Equal("auth.subscription.access_blocked", Assert.Single(audit.Logs).Action);
        Assert.Equal("subscription_lapsed", sessions.RevokedReason);
    }

    [Fact]
    public async Task Restore_that_changes_the_value_audits()
    {
        var tenants = new RecordingTenantRegistry { Current = BuildTenant(blocked: true) };
        var audit = new FakeAuthAuditWriter();
        var metrics = new FakeSubscriptionAccessMetrics();

        await HandleAsync(
            StatusEvent(tenants.Current.Id, "Active"),
            tenants,
            new RecordingSessionRepository(),
            audit,
            metrics
        );

        Assert.Equal("auth.subscription.access_restored", Assert.Single(audit.Logs).Action);
        Assert.Equal(1, metrics.Restored);
    }

    [Fact]
    public async Task Past_due_does_not_block_or_revoke()
    {
        var tenants = new RecordingTenantRegistry();
        var sessions = new RecordingSessionRepository();

        await TenantSubscriptionAccessConsumer.Handle(
            StatusEvent(Guid.NewGuid(), "PastDue"),
            tenants,
            new SessionAccessCutoff(sessions, new QuietDenylist(), new QuietSessionRevocationPublisher()),
            new FakeAuthAuditWriter(),
            new FakeSubscriptionAccessMetrics(),
            new FakeUnitOfWork(),
            new FakeCorrelationContext(),
            NullLogger<TenantSubscriptionStatusChangedIntegrationEvent>.Instance,
            new FakeMessageBus(),
            new OfficeExportWithdrawal(new InMemoryOfficeExportRepository(), new FakeAuthAuditWriter()),
            CancellationToken.None
        );

        Assert.Null(tenants.LastCall);
        Assert.Null(sessions.RevokedReason);
    }

    private static Task HandleAsync(
        TenantSubscriptionStatusChangedIntegrationEvent evt,
        RecordingTenantRegistry tenants,
        RecordingSessionRepository sessions,
        FakeAuthAuditWriter audit,
        FakeSubscriptionAccessMetrics metrics
    ) =>
        TenantSubscriptionAccessConsumer.Handle(
            evt,
            tenants,
            new SessionAccessCutoff(sessions, new QuietDenylist(), new QuietSessionRevocationPublisher()),
            audit,
            metrics,
            new FakeUnitOfWork(),
            new FakeCorrelationContext(),
            NullLogger<TenantSubscriptionStatusChangedIntegrationEvent>.Instance,
            new FakeMessageBus(),
            new OfficeExportWithdrawal(new InMemoryOfficeExportRepository(), new FakeAuthAuditWriter()),
            CancellationToken.None
        );

    private static TenantSubscriptionStatusChangedIntegrationEvent StatusEvent(Guid tenantId, string status) =>
        new()
        {
            TenantId = tenantId,
            TenantSubscriptionId = Guid.NewGuid(),
            Status = status,
            PreviousStatus = "PastDue",
            Reason = nameof(SubscriptionChangeReason.RenewalPaymentFailed),
        };

    private static Tenant BuildTenant(bool blocked)
    {
        var tenant = Tenant.Register(Guid.NewGuid(), "Office", "office", TenantKind.Customer, "Etc/UTC").Value;
        if (blocked)
            tenant.SetBillingAccess(true, "Expired");
        return tenant;
    }

    private sealed class RecordingTenantRegistry : ITenantRegistry
    {
        public bool Blocked { get; private set; }
        public string? Reason { get; private set; }
        public string? LastCall { get; private set; }
        public Tenant? Current { get; init; }

        public Task SetBillingBlockedAsync(Guid tenantId, bool blocked, string? reason, CancellationToken ct = default)
        {
            LastCall = "billing";
            Blocked = blocked;
            Reason = reason;
            return Task.CompletedTask;
        }

        public Task<Tenant?> GetByIdAsync(Guid tenantId, CancellationToken ct = default) => Task.FromResult(Current);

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

    private sealed class RecordingSessionRepository : ISessionRepository
    {
        public Task<IReadOnlyList<UserSession>> GetActiveSessionsByTenantAsync(
            Guid tenantId,
            CancellationToken ct = default
        ) => Task.FromResult<IReadOnlyList<UserSession>>([]);

        public string? RevokedReason { get; private set; }

        public Task<int> RevokeSurfaceTokensAsync(
            Guid sessionId,
            SessionSurface surface,
            string reason,
            CancellationToken ct = default
        ) => throw new NotSupportedException();

        public Task<bool> HasActiveChainAsync(Guid sessionId, SessionSurface surface, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<int> RevokeAllForTenantAsync(Guid tenantId, string reason, CancellationToken ct = default)
        {
            RevokedReason = reason;
            return Task.FromResult(3);
        }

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

        public Task<int> RevokeAllForUserAsync(
            Guid userId,
            string reason,
            Guid? exceptSessionId = null,
            CancellationToken ct = default
        ) => throw new NotSupportedException();
    }

    private sealed class FakeUnitOfWork : IUnitOfWork
    {
        public Task<int> SaveChangesAsync(CancellationToken ct = default) => Task.FromResult(0);
    }

    private sealed class FakeSubscriptionAccessMetrics : ISubscriptionAccessMetrics
    {
        public List<string> Blocked { get; } = [];
        public int Restored { get; private set; }

        public void RecordAccessBlocked(string status) => Blocked.Add(status);

        public void RecordAccessRestored() => Restored++;
    }

    private sealed class FakeCorrelationContext : ICorrelationContext
    {
        public string CorrelationId => "test-correlation-id";

        public void Set(string correlationId) { }

        public IDisposable Push(string correlationId) => NullDisposable.Instance;

        private sealed class NullDisposable : IDisposable
        {
            public static readonly NullDisposable Instance = new();

            public void Dispose() { }
        }
    }

    /// <summary>A5 (G10) — el corte de acceso ahora denylistea y anuncia, no solo revoca en la base.</summary>
    private sealed class QuietDenylist : IAccessTokenDenylist
    {
        public Task DenySessionAsync(Guid sessionId, TimeSpan ttl, CancellationToken ct = default) =>
            Task.CompletedTask;

        public Task<bool> IsSessionDeniedAsync(Guid sessionId, CancellationToken ct = default) =>
            Task.FromResult(false);
    }

    private sealed class QuietSessionRevocationPublisher : ISessionRevocationPublisher
    {
        public Task PublishRevokedAsync(
            Guid tenantId,
            Guid userId,
            Guid sessionId,
            string reason,
            CancellationToken ct = default
        ) => Task.CompletedTask;
    }
}
