using BuildingBlocks.Messaging.AuthIntegrationEvents;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Application.Sessions.Commands;
using TaxVision.Auth.Domain.ApplicationAccess;
using TaxVision.Auth.Domain.Audit;
using TaxVision.Auth.Domain.RefreshTokens;
using TaxVision.Auth.Domain.Tenants;
using TaxVision.Auth.Domain.Users;

namespace TaxVision.Auth.Tests.Application;

/// <summary>
/// APP-012: perder una aplicación corta solo sus sesiones (oficina + canal + actor), con denylist, aviso por socket,
/// revocación y un SessionEnded por sesión. Perder la app no toca la web, y al revés.
/// </summary>
public sealed class RevokeApplicationSessionsHandlerTests
{
    private readonly Guid _tenantId = Guid.NewGuid();
    private readonly InMemorySessionRepository _sessions = new();
    private readonly InMemoryPlanLimitsStore _limits = new();
    private readonly RecordingAccessTokenDenylist _denylist = new();
    private readonly RecordingSessionRevocationPublisher _revocations = new();
    private readonly FakeAuthAuditWriter _audit = new();
    private readonly FakeMessageBus _bus = new();
    private readonly InMemoryApplicationAccessQueries _queries;

    public RevokeApplicationSessionsHandlerTests() => _queries = new InMemoryApplicationAccessQueries(_sessions);

    [Fact]
    public async Task Losing_the_portal_cuts_only_the_web_sessions_of_clients()
    {
        var portal = _queries.Add(_tenantId, UserActorType.CustomerPortal, SessionSurface.Workspace);
        var app = _queries.Add(_tenantId, UserActorType.CustomerPortal, SessionSurface.Mobile);
        var crm = _queries.Add(_tenantId, UserActorType.TenantEmployee, SessionSurface.Workspace);
        _limits.Set(_tenantId, clientPortal: false);

        await HandleAsync(ClientApplication.ClientPortal);

        Assert.False(portal.IsActive);
        Assert.Equal("application_access_removed", portal.RevokedReason);
        Assert.True(app.IsActive);
        Assert.True(crm.IsActive);
        Assert.Equal([portal.Id], _denylist.Denied);
        Assert.Equal([(portal.Id, "application_access_removed")], _revocations.Published);
        var ended = Assert.Single(_bus.Published.OfType<SessionEndedIntegrationEvent>());
        Assert.Equal(portal.Id, ended.SessionId);
        Assert.Equal("application_access_removed", ended.Reason);
        Assert.Contains(_audit.Logs, log => log.Action == AuthAuditAction.ApplicationSessionsRevoked);
    }

    [Fact]
    public async Task Losing_the_app_cuts_only_the_mobile_sessions_of_clients()
    {
        var portal = _queries.Add(_tenantId, UserActorType.CustomerPortal, SessionSurface.Workspace);
        var app = _queries.Add(_tenantId, UserActorType.CustomerPortal, SessionSurface.Mobile);
        var support = _queries.Add(_tenantId, UserActorType.PlatformAdmin, SessionSurface.Mobile);
        _limits.Set(_tenantId, clientMobile: false, lostAtUtc: DateTime.UtcNow.AddDays(-31));

        await HandleAsync(ClientApplication.ClientMobile);

        Assert.False(app.IsActive);
        Assert.True(portal.IsActive);
        Assert.True(support.IsActive);
    }

    [Fact]
    public async Task An_application_restored_before_the_cut_is_left_alone()
    {
        var portal = _queries.Add(_tenantId, UserActorType.CustomerPortal, SessionSurface.Workspace);
        _limits.Set(_tenantId, clientPortal: true);

        await HandleAsync(ClientApplication.ClientPortal);

        Assert.True(portal.IsActive);
        Assert.Empty(_bus.Published);
    }

    [Fact]
    public async Task In_measure_nothing_is_cut_and_the_would_revoke_is_audited()
    {
        var portal = _queries.Add(_tenantId, UserActorType.CustomerPortal, SessionSurface.Workspace);
        _limits.Set(_tenantId, clientPortal: false);

        await HandleAsync(ClientApplication.ClientPortal, ApplicationAccessMode.Measure);

        Assert.True(portal.IsActive);
        Assert.Empty(_bus.Published);
        Assert.Contains(_audit.Logs, log => log.Action == AuthAuditAction.ApplicationAccessWouldDeny);
    }

    private Task HandleAsync(
        ClientApplication application,
        ApplicationAccessMode mode = ApplicationAccessMode.Enforce
    ) =>
        RevokeApplicationSessionsHandler.Handle(
            new RevokeApplicationSessionsCommand(_tenantId, application),
            ApplicationAccessTestKit.Gate(_limits, mode, audit: _audit),
            _queries,
            new SessionAccessCutoff(_sessions, _denylist, _revocations),
            new FakeUnitOfWork(),
            _bus,
            new FakeCorrelationContext(),
            CancellationToken.None
        );
}
