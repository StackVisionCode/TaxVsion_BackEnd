using BuildingBlocks.Messaging;
using BuildingBlocks.Messaging.AuthIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Tenancy;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Application.Tenants.IntegrationEvents;
using TaxVision.Auth.Domain.Tenants;

namespace TaxVision.Auth.Tests.Application;

/// <summary>TEN-4: los avisos de estado se ordenan por la versión de la oficina.</summary>
public sealed class TenantStatusChangedConsumerTests
{
    private readonly Tenant _tenant = Tenant
        .Register(Guid.NewGuid(), "Acme Tax", "acme-tax", TenantKind.Customer, "Etc/UTC")
        .Value;
    private readonly InMemoryTenantRegistry _registry = new();
    private readonly CountingSessions _sessions = new();
    private readonly FakeMessageBus _bus = new();

    public TenantStatusChangedConsumerTests() => _registry.Add(_tenant);

    [Fact]
    public async Task Handle_OlderVersionAfterNewer_IsIgnored()
    {
        await HandleAsync(Status(isActive: true, version: 6));
        await HandleAsync(Status(isActive: false, version: 5));

        Assert.True(_tenant.IsActive);
        Assert.Equal(0, _sessions.TenantRevocations);
    }

    [Fact]
    public async Task Handle_NewerVersion_IsApplied()
    {
        await HandleAsync(Status(isActive: true, version: 5));
        await HandleAsync(Status(isActive: false, version: 6));

        Assert.False(_tenant.IsActive);
        Assert.Equal(1, _sessions.TenantRevocations);
    }

    [Fact]
    public async Task Handle_SameVersionRepeated_CutsSessionsOnce()
    {
        await HandleAsync(Status(isActive: false, version: 5));
        await HandleAsync(Status(isActive: false, version: 5));

        Assert.Equal(1, _sessions.TenantRevocations);
    }

    [Fact]
    public async Task Handle_MessageWithoutVersion_KeepsApplyingAsBefore()
    {
        await HandleAsync(Status(isActive: true, version: 6));
        await HandleAsync(Status(isActive: false, version: null));

        Assert.False(_tenant.IsActive);
    }

    [Fact]
    public async Task Handle_StatusOlderThanARename_IsStillApplied()
    {
        // La versión es una sola por oficina: el renombre v6 no dice nada del estado v5.
        _tenant.ApplyTenantUpdate("Renamed", "Etc/UTC", DateTime.UtcNow, tenantVersion: 6);

        await HandleAsync(Status(isActive: false, version: 5));

        Assert.False(_tenant.IsActive);
    }

    // AUTH-GAP-11 (APP-013): el corte de la oficina avisa SessionEnded por sesión, así se apaga su Push.
    [Fact]
    public async Task Handle_Suspension_PublishesSessionEndedForEachSession()
    {
        var first = TaxVision.Auth.Domain.Sessions.UserSession.Start(_tenant.Id, Guid.NewGuid(), null, null, null);
        var second = TaxVision.Auth.Domain.Sessions.UserSession.Start(
            _tenant.Id,
            Guid.NewGuid(),
            null,
            null,
            null,
            TaxVision.Auth.Domain.RefreshTokens.SessionSurface.Mobile
        );
        _sessions.Active.AddRange([first, second]);

        await HandleAsync(Status(isActive: false, version: 7));

        var ended = _bus.Published.OfType<SessionEndedIntegrationEvent>().ToList();
        Assert.Equal(2, ended.Count);
        Assert.All(ended, evt => Assert.Equal("tenant_suspended", evt.Reason));
        Assert.Contains(ended, evt => evt.SessionId == second.Id && evt.Channel == "Mobile");
    }

    // V2-F5-L12: el cierre trae la ventana de exportación y Auth la copia a su registro.
    [Fact]
    public async Task Closing_copies_the_export_window()
    {
        var endsAt = new DateTime(2027, 3, 1, 0, 0, 0, DateTimeKind.Utc);

        await HandleAsync(
            Status(isActive: false, version: 5) with
            {
                Status = "Closed",
                ExportWindowEndsAtUtc = endsAt,
            }
        );

        Assert.Equal(endsAt, _tenant.ExportWindowEndsAtUtc);
    }

    [Fact]
    public async Task An_older_status_does_not_touch_the_export_window()
    {
        var endsAt = new DateTime(2027, 3, 1, 0, 0, 0, DateTimeKind.Utc);
        await HandleAsync(
            Status(isActive: false, version: 6) with
            {
                Status = "Closed",
                ExportWindowEndsAtUtc = endsAt,
            }
        );

        await HandleAsync(Status(isActive: true, version: 5));

        Assert.Equal(endsAt, _tenant.ExportWindowEndsAtUtc);
        Assert.False(_tenant.IsActive);
    }

    [Fact]
    public async Task Reactivating_clears_the_export_window()
    {
        await HandleAsync(
            Status(isActive: false, version: 5) with
            {
                Status = "Closed",
                ExportWindowEndsAtUtc = DateTime.UtcNow.AddDays(90),
            }
        );

        await HandleAsync(Status(isActive: true, version: 6));

        Assert.Null(_tenant.ExportWindowEndsAtUtc);
    }

    private TenantStatusChangedIntegrationEvent Status(bool isActive, long? version) =>
        new()
        {
            TenantId = _tenant.Id,
            ChangedTenantId = _tenant.Id,
            Status = isActive ? "Active" : "Suspended",
            IsActive = isActive,
            TenantVersion = version,
        };

    private Task HandleAsync(TenantStatusChangedIntegrationEvent evt) =>
        TenantStatusChangedConsumer.Handle(
            evt,
            _registry,
            new SessionAccessCutoff(_sessions, new RecordingAccessTokenDenylist(), new QuietRevocations()),
            new NoSaves(),
            new FakeCorrelationContext(),
            _bus,
            CancellationToken.None
        );

    private sealed class CountingSessions : EmptyUserSessionRepository
    {
        public int TenantRevocations { get; private set; }
        public List<TaxVision.Auth.Domain.Sessions.UserSession> Active { get; } = [];

        public override Task<IReadOnlyList<TaxVision.Auth.Domain.Sessions.UserSession>> GetActiveSessionsByTenantAsync(
            Guid tenantId,
            CancellationToken ct = default
        ) => Task.FromResult<IReadOnlyList<TaxVision.Auth.Domain.Sessions.UserSession>>(Active.ToList());

        public override Task<int> RevokeAllForTenantAsync(Guid tenantId, string reason, CancellationToken ct = default)
        {
            TenantRevocations++;
            return Task.FromResult(0);
        }
    }

    private sealed class NoSaves : IUnitOfWork
    {
        public Task<int> SaveChangesAsync(CancellationToken ct = default) => Task.FromResult(0);
    }

    private sealed class QuietRevocations : ISessionRevocationPublisher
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
