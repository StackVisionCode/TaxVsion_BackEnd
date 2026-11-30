using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Tenants.Queries;
using TaxVision.Auth.Domain.RefreshTokens;
using TaxVision.Auth.Domain.Users;

namespace TaxVision.Auth.Tests.Application;

/// <summary>Inv. 05 A7: «Plan &amp; usage» ve cada aplicación con su estado, la gracia y a cuántos afecta.</summary>
public sealed class GetTenantLimitsHandlerTests
{
    private readonly Guid _tenantId = Guid.NewGuid();
    private readonly InMemorySessionRepository _sessions = new();
    private readonly InMemoryPlanLimitsStore _limits = new();
    private readonly InMemoryApplicationAccessQueries _queries;

    public GetTenantLimitsHandlerTests() => _queries = new InMemoryApplicationAccessQueries(_sessions);

    [Fact]
    public async Task Each_application_comes_with_its_state_grace_and_counts()
    {
        var lostAt = DateTime.UtcNow.AddDays(-10);
        _limits.Set(_tenantId, clientPortal: true, clientMobile: false, lostAtUtc: lostAt);
        _queries.PortalAccounts = 42;
        _queries.Add(_tenantId, UserActorType.CustomerPortal, SessionSurface.Mobile);
        _queries.Add(_tenantId, UserActorType.CustomerPortal, SessionSurface.Mobile);
        _queries.Add(_tenantId, UserActorType.CustomerPortal, SessionSurface.Workspace);

        var result = await HandleAsync();

        var applications = result.Applications!;
        var mobile = applications.Single(a => a.Application == "client_mobile");
        Assert.Equal("Grace", mobile.State);
        Assert.Equal(lostAt.AddDays(30), mobile.GraceEndsAtUtc);
        Assert.Equal(42, mobile.PortalAccounts);
        Assert.Equal(2, mobile.ActiveSessions);
        var portal = applications.Single(a => a.Application == "client_portal");
        Assert.Equal("Allowed", portal.State);
        Assert.Equal(1, portal.ActiveSessions);
        Assert.Equal("NotIncluded", applications.Single(a => a.Application == "crm_mobile").State);
    }

    [Fact]
    public async Task Without_projection_the_client_applications_are_inherited()
    {
        var result = await HandleAsync();

        Assert.Equal("Allowed", result.Applications!.Single(a => a.Application == "client_portal").State);
        Assert.Equal("Allowed", result.Applications!.Single(a => a.Application == "client_mobile").State);
    }

    private async Task<TenantLimitsResponse> HandleAsync()
    {
        var users = StubProxy<IUserRepository>.Create(
            (method, _) =>
                method.Name == nameof(IUserRepository.CountActiveAsync) ? (true, Task.FromResult(3)) : (false, null)
        );
        var invitations = StubProxy<IInvitationRepository>.Create(
            (method, _) =>
                method.Name == nameof(IInvitationRepository.CountPendingAsync)
                    ? (true, Task.FromResult(0))
                    : (false, null)
        );
        var result = await GetTenantLimitsHandler.Handle(
            new GetTenantLimitsQuery(_tenantId),
            _limits,
            users,
            invitations,
            _queries,
            CancellationToken.None
        );
        return result.Value;
    }
}
