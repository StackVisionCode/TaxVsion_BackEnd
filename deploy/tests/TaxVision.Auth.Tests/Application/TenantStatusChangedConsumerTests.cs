using BuildingBlocks.Messaging;
using BuildingBlocks.Messaging.AuthIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Tenancy;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Application.OfficeExports;
using TaxVision.Auth.Application.Tenants.ClosedOfficePortal;
using TaxVision.Auth.Application.Tenants.IntegrationEvents;
using TaxVision.Auth.Domain.OfficeExports;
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
    private readonly PortalPolicies _policies = new();
    private readonly PortalClients _clients = new();
    private readonly SaveOrder _unitOfWork;
    private readonly InMemoryOfficeExportRepository _exports = new();
    private bool _exportEnabled = true;

    public TenantStatusChangedConsumerTests()
    {
        _registry.Add(_tenant);
        _unitOfWork = new SaveOrder(_bus);
    }

    [Fact]
    public async Task Handle_OlderVersionAfterNewer_IsIgnored()
    {
        await HandleAsync(Status(isActive: true, version: 6));
        await HandleAsync(Status(isActive: false, version: 5));

        Assert.True(_tenant.IsActive);
        Assert.Equal(0, _sessions.TenantRevocations);
    }

    [Fact]
    public async Task Reactivating_withdraws_the_pending_export_request_unless_the_office_still_owes()
    {
        var request = OfficeExportRequest
            .Send(
                _tenant.Id,
                Guid.NewGuid(),
                OfficeExportOfficeState.Blocked,
                OfficeExportPurpose.KeepRecords,
                null,
                DateTime.UtcNow
            )
            .Value;
        await _exports.AddAsync(request, CancellationToken.None);
        _tenant.MarkExportRequested(DateTime.UtcNow);
        _tenant.SetBillingAccess(true, "Suspended");

        await HandleAsync(Status(isActive: true, version: 5));
        Assert.True(request.IsPending);

        _tenant.SetBillingAccess(false, null);
        await HandleAsync(Status(isActive: true, version: 6));
        Assert.Equal(OfficeExportRequestStatus.Withdrawn, request.Status);
        Assert.Single(_bus.Published.OfType<OfficeExportStateChangedIntegrationEvent>());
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

    // CP-09 (D-91): al cerrar, cada cliente activo del portal recibe el aviso con su plazo de descarga.
    [Fact]
    public async Task Closing_opens_the_portal_download_window_and_notifies_each_client()
    {
        var closedAt = new DateTime(2026, 12, 11, 15, 0, 0, DateTimeKind.Utc);
        _policies.Policy = ClosedOfficePortalPolicy.CreateDefault(closedAt);
        _policies.Policy.Change(45, "More time", Guid.NewGuid(), closedAt);
        var ana = new ClosedOfficePortalClient(Guid.NewGuid(), "ana@client.test", "Ana");
        var ben = new ClosedOfficePortalClient(Guid.NewGuid(), "ben@client.test", null);
        _clients.Active.AddRange([ana, ben]);

        await HandleAsync(Closed(version: 5, occurredOn: closedAt));

        Assert.Equal(closedAt.AddDays(45), _tenant.PortalDownloadEndsAtUtc);
        var notices = _bus.Published.OfType<ClosedOfficePortalNoticeRequestedIntegrationEvent>().ToList();
        Assert.Equal(2, notices.Count);
        Assert.All(
            notices,
            notice =>
            {
                Assert.Equal(_tenant.Id, notice.TenantId);
                Assert.Equal("Acme Tax", notice.OfficeName);
                Assert.Equal("acme-tax.taxoffix.test", notice.OfficeHost);
                Assert.Equal(closedAt.AddDays(45), notice.AccessEndsAtUtc);
            }
        );
        Assert.Contains(notices, notice => notice.UserId == ana.UserId && notice.Email == ana.Email);
        Assert.Contains(notices, notice => notice.UserId == ben.UserId && notice.FirstName == null);
        // Guardar antes de publicar.
        Assert.Equal(0, _unitOfWork.PublishedBeforeSave);
    }

    // Con la bandera apagada nadie podría entrar: ni plazo ni correo que lo prometa.
    [Fact]
    public async Task With_the_closed_office_access_off_there_is_no_window_and_no_notice()
    {
        _exportEnabled = false;
        _clients.Active.Add(new ClosedOfficePortalClient(Guid.NewGuid(), "ana@client.test", "Ana"));

        await HandleAsync(Closed(version: 5, occurredOn: DateTime.UtcNow));

        Assert.False(_tenant.IsActive);
        Assert.Null(_tenant.PortalDownloadEndsAtUtc);
        Assert.Empty(_bus.Published.OfType<ClosedOfficePortalNoticeRequestedIntegrationEvent>());
    }

    [Fact]
    public async Task Without_a_saved_policy_the_window_is_thirty_days()
    {
        var closedAt = new DateTime(2026, 12, 11, 15, 0, 0, DateTimeKind.Utc);

        await HandleAsync(Closed(version: 5, occurredOn: closedAt));

        Assert.Equal(closedAt.AddDays(30), _tenant.PortalDownloadEndsAtUtc);
    }

    [Fact]
    public async Task A_suspension_opens_no_portal_window_and_sends_no_notice()
    {
        _clients.Active.Add(new ClosedOfficePortalClient(Guid.NewGuid(), "ana@client.test", "Ana"));

        await HandleAsync(Status(isActive: false, version: 5));

        Assert.Null(_tenant.PortalDownloadEndsAtUtc);
        Assert.Empty(_bus.Published.OfType<ClosedOfficePortalNoticeRequestedIntegrationEvent>());
    }

    [Fact]
    public async Task A_later_close_notice_keeps_the_first_window_and_does_not_notify_again()
    {
        var closedAt = new DateTime(2026, 12, 11, 15, 0, 0, DateTimeKind.Utc);
        _clients.Active.Add(new ClosedOfficePortalClient(Guid.NewGuid(), "ana@client.test", "Ana"));
        await HandleAsync(Closed(version: 5, occurredOn: closedAt));

        await HandleAsync(Closed(version: 6, occurredOn: closedAt.AddDays(3)));

        Assert.Equal(closedAt.AddDays(30), _tenant.PortalDownloadEndsAtUtc);
        Assert.Single(_bus.Published.OfType<ClosedOfficePortalNoticeRequestedIntegrationEvent>());
    }

    [Fact]
    public async Task Reactivating_clears_the_portal_window()
    {
        await HandleAsync(Closed(version: 5, occurredOn: DateTime.UtcNow));

        await HandleAsync(Status(isActive: true, version: 6));

        Assert.Null(_tenant.PortalDownloadEndsAtUtc);
    }

    private TenantStatusChangedIntegrationEvent Closed(long version, DateTime occurredOn) =>
        Status(isActive: false, version) with
        {
            Status = "Closed",
            ExportWindowEndsAtUtc = occurredOn.AddDays(90),
            OccurredOn = occurredOn,
        };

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
            _unitOfWork,
            new FakeCorrelationContext(),
            _bus,
            new ClosedOfficePortalNotices(
                _policies,
                _clients,
                FixedPlatformSettings.For("taxoffix.test"),
                new ClosedTenantExportWindow(
                    Microsoft.Extensions.Options.Options.Create(
                        new ClosedTenantExportOptions { Enabled = _exportEnabled }
                    )
                )
            ),
            new OfficeExportWithdrawal(_exports, new FakeAuthAuditWriter()),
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

    // Cuántos mensajes salieron antes del primer guardado.
    private sealed class SaveOrder(FakeMessageBus bus) : IUnitOfWork
    {
        public int PublishedBeforeSave { get; private set; } = -1;

        public Task<int> SaveChangesAsync(CancellationToken ct = default)
        {
            if (PublishedBeforeSave < 0)
                PublishedBeforeSave = bus.Published.Count;
            return Task.FromResult(0);
        }
    }

    private sealed class PortalPolicies : IClosedOfficePortalPolicyRepository
    {
        public ClosedOfficePortalPolicy? Policy { get; set; }

        public Task<ClosedOfficePortalPolicy?> GetAsync(CancellationToken ct = default) => Task.FromResult(Policy);

        public Task AddAsync(ClosedOfficePortalPolicy policy, CancellationToken ct = default)
        {
            Policy = policy;
            return Task.CompletedTask;
        }
    }

    private sealed class PortalClients : IClosedOfficePortalClients
    {
        public List<ClosedOfficePortalClient> Active { get; } = [];

        public Task<IReadOnlyList<ClosedOfficePortalClient>> ListActiveAsync(
            Guid tenantId,
            CancellationToken ct = default
        ) => Task.FromResult<IReadOnlyList<ClosedOfficePortalClient>>(Active.ToList());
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
