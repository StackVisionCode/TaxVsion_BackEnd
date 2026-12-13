using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Common;

namespace TaxVision.Auth.Tests.Application;

/// <summary>
/// SP-27 (D-97): Turnstile en el alta y en "forgot password" siempre; en el login solo tras 3 fallos de la cuenta o
/// de la IP. Sin clave (local) no se exige. La app móvil no manda token en "forgot": sale el mismo 202 sin efecto.
/// </summary>
public sealed class BotChallengeGateTests
{
    private const string Ip = "203.0.113.7";
    private readonly FakeVerifier _verifier = new();
    private readonly InMemoryFailures _failures = new();

    private BotChallengeGate Gate() => new(_verifier, _failures, NullLogger<BotChallengeGate>.Instance);

    [Fact]
    public async Task Signup_requires_a_valid_token()
    {
        Assert.Equal(BotChallengeGate.Required, (await Gate().RequireAsync(null, Ip, default)).Error);
        Assert.Equal(BotChallengeGate.Required, (await Gate().RequireAsync("bad", Ip, default)).Error);
        Assert.True((await Gate().RequireAsync(FakeVerifier.Good, Ip, default)).IsSuccess);
    }

    [Fact]
    public async Task Without_a_key_nothing_is_required()
    {
        _verifier.Ready = false;

        Assert.True((await Gate().RequireAsync(null, Ip, default)).IsSuccess);
        Assert.Equal(ForgotPasswordCheck.Proceed, await Gate().CheckForgotPasswordAsync(null, Ip, default));
        Assert.False(Gate().Describe().Enabled);
    }

    [Fact]
    public async Task Cloudflare_down_fails_closed_with_its_own_error()
    {
        _verifier.Down = true;

        Assert.Equal(BotChallengeGate.Unavailable, (await Gate().RequireAsync(FakeVerifier.Good, Ip, default)).Error);
    }

    [Fact]
    public async Task Login_asks_for_the_check_only_after_three_failures_of_the_account()
    {
        var gate = Gate();
        for (var i = 0; i < BotChallengeGate.LoginFailuresBeforeChallenge; i++)
        {
            Assert.True((await gate.CheckLoginAsync("ana@example.com", null, Ip, default)).IsSuccess);
            await gate.RegisterLoginFailureAsync("ana@example.com", "198.51.100.1", default);
        }

        Assert.Equal(
            BotChallengeGate.Required,
            (await gate.CheckLoginAsync("ana@example.com", null, Ip, default)).Error
        );
        Assert.True((await gate.CheckLoginAsync("ana@example.com", FakeVerifier.Good, Ip, default)).IsSuccess);
        Assert.True((await gate.CheckLoginAsync("bob@example.com", null, Ip, default)).IsSuccess);
    }

    [Fact]
    public async Task Login_asks_for_the_check_after_three_failures_from_the_same_ip()
    {
        var gate = Gate();
        foreach (var email in new[] { "a@example.com", "b@example.com", "c@example.com" })
            await gate.RegisterLoginFailureAsync(email, Ip, default);

        Assert.Equal(BotChallengeGate.Required, (await gate.CheckLoginAsync("d@example.com", null, Ip, default)).Error);
        Assert.True((await gate.CheckLoginAsync("d@example.com", null, "192.0.2.9", default)).IsSuccess);
    }

    [Fact]
    public async Task A_good_login_clears_the_account_counter()
    {
        var gate = Gate();
        for (var i = 0; i < BotChallengeGate.LoginFailuresBeforeChallenge; i++)
            await gate.RegisterLoginFailureAsync("ana@example.com", $"198.51.100.{i}", default);

        await gate.ResetLoginFailuresAsync("ana@example.com", default);

        Assert.True((await gate.CheckLoginAsync("ana@example.com", null, Ip, default)).IsSuccess);
    }

    [Fact]
    public async Task Forgot_password_without_token_is_a_silent_no_op_and_a_bad_token_is_refused()
    {
        var gate = Gate();

        Assert.Equal(ForgotPasswordCheck.SilentlySkip, await gate.CheckForgotPasswordAsync(null, Ip, default));
        Assert.Equal(ForgotPasswordCheck.Refuse, await gate.CheckForgotPasswordAsync("bad", Ip, default));
        Assert.Equal(ForgotPasswordCheck.Proceed, await gate.CheckForgotPasswordAsync(FakeVerifier.Good, Ip, default));
    }

    private sealed class FakeVerifier : IBotChallengeVerifier
    {
        public const string Good = "good-token";
        public bool Ready { get; set; } = true;
        public bool Down { get; set; }

        public bool IsReady => Ready;
        public string? SiteKey => Ready ? "site-key" : null;
        public string Action => "auth";

        public Task<BotCheckOutcome> VerifyAsync(string? token, string? clientIp, CancellationToken ct) =>
            Task.FromResult(
                !Ready ? BotCheckOutcome.NotConfigured
                : Down ? BotCheckOutcome.Unavailable
                : token == Good ? BotCheckOutcome.Passed
                : BotCheckOutcome.Rejected
            );
    }

    private sealed class InMemoryFailures : IBotChallengeFailureCounter
    {
        private readonly Dictionary<string, int> _counts = [];

        public Task<bool> ReachedAsync(string email, string? ipAddress, int threshold, CancellationToken ct) =>
            Task.FromResult(
                _counts.GetValueOrDefault("a:" + email) >= threshold
                    || (ipAddress is not null && _counts.GetValueOrDefault("i:" + ipAddress) >= threshold)
            );

        public Task RegisterAsync(string email, string? ipAddress, CancellationToken ct)
        {
            _counts["a:" + email] = _counts.GetValueOrDefault("a:" + email) + 1;
            if (ipAddress is not null)
                _counts["i:" + ipAddress] = _counts.GetValueOrDefault("i:" + ipAddress) + 1;
            return Task.CompletedTask;
        }

        public Task ResetAccountAsync(string email, CancellationToken ct)
        {
            _counts.Remove("a:" + email);
            return Task.CompletedTask;
        }
    }
}
