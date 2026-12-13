using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Application.Credentials.Commands;
using TaxVision.Auth.Infrastructure.Security;
using Xunit;

namespace TaxVision.Auth.Tests.Application;

// F3-03 (SP-26): una contraseña que aparece en filtraciones públicas se rechaza igual que una demasiado común.
public sealed class BreachedPasswordTests
{
    // SHA-1 de "password": 5BAA6 + 1E4C9B93F3F0682250B6CF8331B7EE68FD8.
    private const string Suffix = "1E4C9B93F3F0682250B6CF8331B7EE68FD8";

    [Fact]
    public async Task A_breached_password_is_rejected_when_changing_it()
    {
        var world = new AccountSessionFixture();

        var result = await ChangePasswordHandler.Handle(
            new ChangePasswordCommand(world.Admin.Id, Guid.NewGuid(), "secret", "a-brand-new-passphrase"),
            world.Users,
            new InMemoryCredentialTokenRepository(),
            new PrefixedPasswordHasher(),
            world.Tenants,
            new SessionAccessCutoff(world.Sessions, world.Denylist, new RecordingSessionRevocationPublisher()),
            new InMemoryMfaRepository(),
            world.Audit,
            world.Request,
            world.Correlation,
            world.UnitOfWork,
            new FakeMessageBus(),
            new FixedBreachCheck(true),
            CancellationToken.None
        );

        Assert.Equal("User.Password", result.Error.Code);
        Assert.Equal("Password is too common.", result.Error.Message);
    }

    [Fact]
    public async Task Only_the_hash_prefix_leaves_and_a_listed_suffix_counts_as_breached()
    {
        var handler = new RangeHandler($"0018A45C4D1DEF81644B54AB7F969B88D65:0\r\n{Suffix}:3730471\r\n");

        Assert.True(await Check(handler).IsBreachedAsync("password", CancellationToken.None));
        Assert.EndsWith("/range/5BAA6", handler.Requested!.AbsoluteUri);
    }

    [Fact]
    public async Task A_padding_entry_with_count_zero_is_not_a_breach()
    {
        Assert.False(await Check(new RangeHandler($"{Suffix}:0\r\n")).IsBreachedAsync("password", default));
    }

    [Fact]
    public async Task If_the_service_fails_the_password_is_not_blocked()
    {
        var handler = new RangeHandler("", HttpStatusCode.ServiceUnavailable);

        Assert.False(await Check(handler).IsBreachedAsync("password", default));
    }

    [Fact]
    public async Task Turned_off_it_asks_nothing()
    {
        var handler = new RangeHandler($"{Suffix}:5\r\n");

        Assert.False(await Check(handler, enabled: false).IsBreachedAsync("password", default));
        Assert.Null(handler.Requested);
    }

    private static PwnedPasswordsCheck Check(RangeHandler handler, bool enabled = true) =>
        new(
            new HttpClient(handler) { BaseAddress = new Uri("https://api.pwnedpasswords.test/") },
            Options.Create(new BreachedPasswordOptions { Enabled = enabled }),
            NullLogger<PwnedPasswordsCheck>.Instance
        );

    private sealed class RangeHandler(string body, HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler
    {
        public Uri? Requested { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requested = request.RequestUri;
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) });
        }
    }
}

internal sealed class FixedBreachCheck(bool breached) : IBreachedPasswordCheck
{
    public Task<bool> IsBreachedAsync(string password, CancellationToken ct) => Task.FromResult(breached);
}
