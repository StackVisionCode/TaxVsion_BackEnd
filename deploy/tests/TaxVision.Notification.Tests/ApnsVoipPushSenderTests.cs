using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Notification.Application.Abstractions;
using TaxVision.Notification.Application.Push.Apple;
using TaxVision.Notification.Infrastructure.Push;

namespace TaxVision.Notification.Tests;

/// <summary>Petición a APNs, JWT reutilizado y qué significa cada respuesta de Apple.</summary>
public sealed class ApnsVoipPushSenderTests : IDisposable
{
    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly MovingClock _clock = new();
    private readonly AppleStub _apple = new();
    private readonly FakeAppleSettings _settings = new();

    public ApnsVoipPushSenderTests() =>
        _settings.Current = new(
            true,
            "KEY1234567",
            "TEAM123456",
            "com.taxoffix.mileage",
            false,
            _key.ExportPkcs8PrivateKeyPem()
        );

    public void Dispose() => _key.Dispose();

    [Fact]
    public async Task Sends_a_voip_request_signed_with_the_key()
    {
        var expires = new DateTime(2026, 12, 7, 21, 1, 0, DateTimeKind.Utc);

        var result = await Sender()
            .SendAsync(new("a1b2", new Dictionary<string, string> { ["type"] = "call.incoming" }, expires));

        Assert.True(result.IsSuccess);
        var request = Assert.Single(_apple.Requests);
        Assert.Equal("https://api.push.apple.com/3/device/a1b2", request.Url);
        Assert.Equal(HttpVersion.Version20, request.Version);
        Assert.Equal("voip", request.Headers["apns-push-type"]);
        Assert.Equal("com.taxoffix.mileage.voip", request.Headers["apns-topic"]);
        Assert.Equal("10", request.Headers["apns-priority"]);
        Assert.Equal(new DateTimeOffset(expires).ToUnixTimeSeconds().ToString(), request.Headers["apns-expiration"]);
        using var body = JsonDocument.Parse(request.Body);
        Assert.Equal(JsonValueKind.Object, body.RootElement.GetProperty("aps").ValueKind);
        Assert.Equal("call.incoming", body.RootElement.GetProperty("type").GetString());
        AssertSigned(request.Headers["Authorization"]);
    }

    // Apple rechaza un JWT por envío y uno de más de una hora.
    [Fact]
    public async Task The_provider_token_is_reused_and_renewed_before_an_hour()
    {
        var sender = Sender();

        await sender.SendAsync(Push());
        _clock.Advance(TimeSpan.FromMinutes(30));
        await sender.SendAsync(Push());
        _clock.Advance(TimeSpan.FromMinutes(20));
        await sender.SendAsync(Push());

        var tokens = _apple.Requests.Select(r => r.Headers["Authorization"]).ToArray();
        Assert.Equal(tokens[0], tokens[1]);
        Assert.NotEqual(tokens[1], tokens[2]);
    }

    [Theory]
    [InlineData(410, "Unregistered", PushErrorCodes.TokenInvalid)]
    [InlineData(400, "BadDeviceToken", PushErrorCodes.InvalidArgument)]
    [InlineData(403, "InvalidProviderToken", PushErrorCodes.ThirdPartyAuthError)]
    [InlineData(403, "ExpiredProviderToken", PushErrorCodes.Unavailable)]
    [InlineData(429, "TooManyRequests", PushErrorCodes.QuotaExceeded)]
    [InlineData(503, "Shutdown", PushErrorCodes.Unavailable)]
    public async Task Maps_the_apple_response(int status, string reason, string expected)
    {
        _apple.Respond(status, reason);

        var result = await Sender().SendAsync(Push());

        Assert.Equal(expected, result.Error.Code);
    }

    [Fact]
    public async Task Turned_off_without_a_key_or_with_a_broken_one_it_calls_nobody()
    {
        var good = _settings.Current!;
        foreach (var current in new[] { good with { Enabled = false }, null, good with { PrivateKey = "broken" } })
        {
            _settings.Current = current;
            Assert.Equal(PushErrorCodes.NotConfigured, (await Sender().SendAsync(Push())).Error.Code);
        }

        Assert.Empty(_apple.Requests);
    }

    [Fact]
    public async Task A_change_in_the_console_signs_again_at_once()
    {
        var sender = Sender();
        await sender.SendAsync(Push());
        _settings.Current = _settings.Current! with { KeyId = "KEY7654321", UseSandbox = true };
        await sender.SendAsync(Push());

        Assert.NotEqual(_apple.Requests[0].Headers["Authorization"], _apple.Requests[1].Headers["Authorization"]);
        Assert.StartsWith("https://api.sandbox.push.apple.com/", _apple.Requests[1].Url);
    }

    // Apple revisa la clave antes que el teléfono: quejarse solo del teléfono significa que la clave sirve.
    [Theory]
    [InlineData(400, "BadDeviceToken", AppleCallPushOutcome.Succeeded, null)]
    [InlineData(403, "InvalidProviderToken", AppleCallPushOutcome.Rejected, "privateKey")]
    [InlineData(403, "BadEnvironmentKeyInToken", AppleCallPushOutcome.Rejected, "environment")]
    [InlineData(400, "TopicDisallowed", AppleCallPushOutcome.Rejected, "bundleId")]
    [InlineData(503, "Shutdown", AppleCallPushOutcome.Unreachable, null)]
    public async Task The_key_test_rings_no_phone(
        int status,
        string reason,
        AppleCallPushOutcome expected,
        string? field
    )
    {
        _apple.Respond(status, reason);
        var tester = new AppleCallPushTester(_apple, _clock, NullLogger<AppleCallPushTester>.Instance);

        var check = await tester.TestAsync(_settings.Current!, default);

        Assert.Equal(new AppleCallPushCheck(expected, field), check);
        Assert.EndsWith("/3/device/" + new string('0', 64), Assert.Single(_apple.Requests).Url);
    }

    private ApnsVoipPushSender Sender() =>
        new(
            _apple,
            new ApnsTokenProvider(_clock, NullLogger<ApnsTokenProvider>.Instance),
            _settings,
            NullLogger<ApnsVoipPushSender>.Instance
        );

    private static VoipPushMessage Push() => new("a1b2", new Dictionary<string, string>(), DateTime.UtcNow);

    private void AssertSigned(string authorization)
    {
        var parts = authorization["bearer ".Length..].Split('.');
        Assert.Equal(3, parts.Length);
        using var header = JsonDocument.Parse(Decode(parts[0]));
        using var claims = JsonDocument.Parse(Decode(parts[1]));
        Assert.Equal("KEY1234567", header.RootElement.GetProperty("kid").GetString());
        Assert.Equal("TEAM123456", claims.RootElement.GetProperty("iss").GetString());
        Assert.True(
            _key.VerifyData(
                Encoding.ASCII.GetBytes($"{parts[0]}.{parts[1]}"),
                Decode(parts[2]),
                HashAlgorithmName.SHA256
            )
        );
    }

    private static byte[] Decode(string value) =>
        Convert.FromBase64String(value.Replace('-', '+').Replace('_', '/').PadRight((value.Length + 3) / 4 * 4, '='));

    private sealed class FakeAppleSettings : IAppleCallPushSettings
    {
        public AppleCallPushCredentials? Current { get; set; }

        public Task<AppleCallPushCredentials?> CurrentAsync(CancellationToken ct) => Task.FromResult(Current);

        public void Invalidate() { }
    }

    private sealed class MovingClock : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 12, 7, 21, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }

    private sealed record Sent(string Url, Version Version, Dictionary<string, string> Headers, string Body);

    private sealed class AppleStub : HttpMessageHandler, IHttpClientFactory
    {
        private int _status = 200;
        private string _reason = string.Empty;

        public List<Sent> Requests { get; } = [];

        public void Respond(int status, string reason) => (_status, _reason) = (status, reason);

        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(
                new(
                    request.RequestUri!.ToString(),
                    request.Version,
                    request.Headers.ToDictionary(h => h.Key, h => string.Join(',', h.Value)),
                    await request.Content!.ReadAsStringAsync(ct)
                )
            );
            return new HttpResponseMessage((HttpStatusCode)_status)
            {
                Content = new StringContent(_status == 200 ? string.Empty : $$"""{"reason":"{{_reason}}"}"""),
            };
        }
    }
}
