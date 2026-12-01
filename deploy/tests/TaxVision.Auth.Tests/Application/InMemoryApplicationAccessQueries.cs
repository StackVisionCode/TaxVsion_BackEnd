using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Domain.RefreshTokens;
using TaxVision.Auth.Domain.Sessions;
using TaxVision.Auth.Domain.Users;

namespace TaxVision.Auth.Tests.Application;

/// <summary>Sesiones con el actor de su dueño, en memoria, para las consultas por aplicación.</summary>
internal sealed class InMemoryApplicationAccessQueries(InMemorySessionRepository sessions) : IApplicationAccessQueries
{
    private readonly Dictionary<Guid, UserActorType> _actorBySession = [];

    public List<Guid> TenantsWithExpiredGrace { get; } = [];
    public int PortalAccounts { get; set; }

    public UserSession Add(Guid tenantId, UserActorType actor, SessionSurface surface)
    {
        var session = UserSession.Start(tenantId, Guid.NewGuid(), null, null, null, surface);
        sessions.Sessions.Add(session);
        _actorBySession[session.Id] = actor;
        return session;
    }

    public Task<IReadOnlyList<UserSession>> GetActiveSessionsAsync(
        Guid tenantId,
        ApplicationSessionScope scope,
        CancellationToken ct = default
    ) => Task.FromResult<IReadOnlyList<UserSession>>(Matching(tenantId, scope).ToList());

    public Task<int> CountActiveSessionsAsync(
        Guid tenantId,
        ApplicationSessionScope scope,
        CancellationToken ct = default
    ) => Task.FromResult(Matching(tenantId, scope).Count());

    public Task<int> CountActivePortalAccountsAsync(Guid tenantId, CancellationToken ct = default) =>
        Task.FromResult(PortalAccounts);

    public int PendingPortalInvitations { get; set; }

    public Task<int> CountPendingPortalInvitationsAsync(Guid tenantId, CancellationToken ct = default) =>
        Task.FromResult(PendingPortalInvitations);

    public Task<IReadOnlyList<Guid>> FindTenantsWithExpiredMobileGraceAsync(
        DateTime lostBeforeUtc,
        int take,
        CancellationToken ct = default
    ) => Task.FromResult<IReadOnlyList<Guid>>(TenantsWithExpiredGrace.Take(take).ToList());

    private IEnumerable<UserSession> Matching(Guid tenantId, ApplicationSessionScope scope) =>
        sessions.Sessions.Where(session =>
            session.TenantId == tenantId
            && session.IsActive
            && session.Channel == scope.Channel
            && _actorBySession.TryGetValue(session.Id, out var actor)
            && scope.Actors.Contains(actor)
        );
}
