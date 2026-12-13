using Microsoft.Extensions.Options;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Domain.RefreshTokens;
using TaxVision.Auth.Domain.Sessions;
using TaxVision.Auth.Domain.Sessions.Events;
using TaxVision.Auth.Domain.Users;
using TaxVision.Auth.Infrastructure.Security;
using Xunit;

namespace TaxVision.Auth.Tests.Application;

// F3-03 (SP-26): iniciar sesión desde un navegador y sistema que la cuenta nunca usó deja el aviso de dispositivo nuevo.
public sealed class NewDeviceSignInTests
{
    private const string Chrome131 =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";
    private const string Chrome132 =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/132.0.6834.83 Safari/537.36";
    private const string SafariIphone =
        "Mozilla/5.0 (iPhone; CPU iPhone OS 17_5 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/17.5 Mobile/15E148 Safari/604.1";

    [Fact]
    public async Task A_browser_the_account_never_used_flags_the_session()
    {
        var events = await SignInAsync(userAgent: SafariIphone, seen: [Chrome131]);

        var flagged = Assert.IsType<SignedInFromNewDevice>(Assert.Single(events));
        Assert.Equal(SafariIphone, flagged.UserAgent);
        Assert.Equal("203.0.113.9", flagged.IpAddress);
    }

    [Fact]
    public async Task A_browser_update_is_not_a_new_device()
    {
        Assert.Empty(await SignInAsync(userAgent: Chrome132, seen: [Chrome131]));
    }

    [Fact]
    public async Task The_first_sign_in_of_the_account_does_not_alert()
    {
        Assert.Empty(await SignInAsync(userAgent: SafariIphone, seen: []));
    }

    [Fact]
    public async Task Without_a_user_agent_nothing_is_flagged()
    {
        Assert.Empty(await SignInAsync(userAgent: null, seen: [Chrome131]));
    }

    private static async Task<IReadOnlyList<BuildingBlocks.Domain.IDomainEvent>> SignInAsync(
        string? userAgent,
        IReadOnlyList<string?> seen
    )
    {
        var user = User.Register(
            Guid.NewGuid(),
            "Eve",
            "Staff",
            "eve@example.com",
            "hash",
            UserActorType.TenantEmployee
        ).Value;
        var sessions = new InMemorySessionRepository();
        var issuer = new AuthSessionIssuer(
            sessions,
            new PredictableTokenService(),
            new CapturingJwtTokenGenerator(),
            new BrowserRequest(userAgent),
            Options.Create(new RefreshTokenOptions()),
            new InMemoryMfaRepository(),
            Options.Create(new MfaOptions { Enforced = false }),
            new NoSessionLocationResolver(),
            new FixedOperatorAttestation(),
            devices: new SeenDevices(seen)
        );

        await issuer.StartSessionAsync(user, "UTC", [], ["pwd"], "Browser", SessionSurface.Workspace);

        return Assert.Single(sessions.Sessions).DomainEvents;
    }

    private sealed class BrowserRequest(string? userAgent) : IRequestContext
    {
        public string? IpAddress => "203.0.113.9";
        public string? UserAgent => userAgent;
        public string? ActorType => null;
    }

    private sealed class SeenDevices(IReadOnlyList<string?> seen) : ISessionDeviceHistory
    {
        public Task<IReadOnlyList<string?>> GetUserAgentsAsync(Guid userId, CancellationToken ct) =>
            Task.FromResult(seen);
    }
}
