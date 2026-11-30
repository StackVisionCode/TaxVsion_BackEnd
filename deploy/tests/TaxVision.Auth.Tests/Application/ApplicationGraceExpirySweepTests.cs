using BuildingBlocks.Messaging.AuthIntegrationEvents;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Application.Sessions;
using TaxVision.Auth.Domain.RefreshTokens;
using TaxVision.Auth.Domain.Users;

namespace TaxVision.Auth.Tests.Application;

/// <summary>APP-014: al vencer los 30 días de gracia, la pasada de mantenimiento cierra las sesiones de la app.</summary>
public sealed class ApplicationGraceExpirySweepTests
{
    private static readonly DateTime Now = new(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc);
    private readonly Guid _tenantId = Guid.NewGuid();
    private readonly InMemorySessionRepository _sessions = new();
    private readonly InMemoryPlanLimitsStore _limits = new();
    private readonly RecordingAccessTokenDenylist _denylist = new();
    private readonly FakeMessageBus _bus = new();
    private readonly InMemoryApplicationAccessQueries _queries;

    public ApplicationGraceExpirySweepTests() => _queries = new InMemoryApplicationAccessQueries(_sessions);

    [Fact]
    public async Task On_day_thirty_the_app_sessions_are_closed_and_announced()
    {
        var app = _queries.Add(_tenantId, UserActorType.CustomerPortal, SessionSurface.Mobile);
        var portal = _queries.Add(_tenantId, UserActorType.CustomerPortal, SessionSurface.Workspace);
        _limits.Set(_tenantId, clientMobile: false, lostAtUtc: Now.AddDays(-30));

        var closed = await CloseAsync();

        Assert.True(closed);
        Assert.False(app.IsActive);
        Assert.True(portal.IsActive);
        Assert.Equal([app.Id], _denylist.Denied);
        var ended = Assert.Single(_bus.Published.OfType<SessionEndedIntegrationEvent>());
        Assert.Equal("application_access_removed", ended.Reason);
    }

    [Fact]
    public async Task On_day_twenty_nine_nothing_happens()
    {
        var app = _queries.Add(_tenantId, UserActorType.CustomerPortal, SessionSurface.Mobile);
        _limits.Set(_tenantId, clientMobile: false, lostAtUtc: Now.AddDays(-29));

        var closed = await CloseAsync();

        Assert.False(closed);
        Assert.True(app.IsActive);
        Assert.Empty(_bus.Published);
    }

    [Fact]
    public async Task Running_twice_announces_once()
    {
        _queries.Add(_tenantId, UserActorType.CustomerPortal, SessionSurface.Mobile);
        _limits.Set(_tenantId, clientMobile: false, lostAtUtc: Now.AddDays(-45));

        Assert.True(await CloseAsync());
        Assert.False(await CloseAsync());

        Assert.Single(_bus.Published.OfType<SessionEndedIntegrationEvent>());
    }

    private Task<bool> CloseAsync() =>
        ApplicationGraceExpirySweep.CloseAsync(
            _tenantId,
            _limits,
            _queries,
            new SessionAccessCutoff(_sessions, _denylist, new RecordingSessionRevocationPublisher()),
            _bus,
            Now,
            CancellationToken.None
        );
}
