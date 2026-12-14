using System.Net;
using System.Net.Sockets;
using System.Text;
using BuildingBlocks.Infrastructure.Resilience;
using MailKit.Net.Smtp;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TaxVision.Postmaster.Application.Abstractions;
using TaxVision.Postmaster.Domain.Sending;
using TaxVision.Postmaster.Infrastructure.Providers.Smtp;

namespace TaxVision.Postmaster.Tests.Providers;

/// <summary>
/// El relay contesta al destinatario tanto cuando la dirección es mala como cuando se agotó el cupo de la
/// cuenta: lo primero es del destinatario; lo segundo es del proveedor y habilita el respaldo.
/// </summary>
public sealed class SmtpRecipientRejectionTests
{
    private const string QuotaText = "Your monthly email allowance is exhausted";

    [Theory]
    [InlineData(550)]
    [InlineData(452)]
    public async Task An_exhausted_account_quota_is_a_provider_failure_with_its_real_reason(int status)
    {
        await using var relay = new FakeRelay(_ => $"{status} {QuotaText}");

        var result = await SendAsync(relay, "cliente@example.com");

        Assert.False(result.Success);
        Assert.Equal(ProviderFailureKind.Account, result.ProviderFailure);
        Assert.Contains(QuotaText, result.ErrorReason);
        Assert.Equal(1, relay.Envelopes);
        Assert.Equal(0, relay.Delivered);
    }

    [Fact]
    public async Task An_exhausted_quota_does_not_blame_one_of_several_recipients()
    {
        await using var relay = new FakeRelay(_ => $"550 {QuotaText}");

        var result = await SendAsync(relay, "uno@example.com", "dos@example.com");

        Assert.Equal(ProviderFailureKind.Account, result.ProviderFailure);
        Assert.Empty(result.RecipientOutcomes);
        Assert.Equal(1, relay.Envelopes);
    }

    [Fact]
    public async Task A_single_bad_address_fails_with_the_relay_reason_and_never_uses_the_backup()
    {
        await using var relay = new FakeRelay(_ => "550 No such user here");

        var result = await SendAsync(relay, "nadie@example.com");

        Assert.False(result.Success);
        Assert.Null(result.ProviderFailure);
        Assert.Contains("No such user here", result.ErrorReason);
        Assert.Equal(RecipientSendStatus.Rejected, Assert.Single(result.RecipientOutcomes).Status);
        Assert.Equal(1, relay.Envelopes);
    }

    [Fact]
    public async Task A_full_mailbox_is_still_the_recipients_problem()
    {
        await using var relay = new FakeRelay(_ => "552 Mailbox quota exceeded for this user");

        var result = await SendAsync(relay, "lleno@example.com");

        Assert.Null(result.ProviderFailure);
        Assert.Equal(RecipientSendStatus.Rejected, Assert.Single(result.RecipientOutcomes).Status);
    }

    [Fact]
    public async Task With_one_bad_address_the_rest_still_get_the_email()
    {
        await using var relay = new FakeRelay(to =>
            to.Contains("nadie", StringComparison.Ordinal) ? "550 No such user here" : "250 OK"
        );

        var result = await SendAsync(relay, "nadie@example.com", "cliente@example.com");

        Assert.True(result.Success);
        Assert.Equal(1, relay.Delivered);
        Assert.Equal(
            RecipientSendStatus.Rejected,
            result.RecipientOutcomes.Single(r => r.Address == "nadie@example.com").Status
        );
        Assert.Equal(
            RecipientSendStatus.Sent,
            result.RecipientOutcomes.Single(r => r.Address == "cliente@example.com").Status
        );
    }

    private static Task<SendResult> SendAsync(FakeRelay relay, params string[] recipients)
    {
        var sender = new SmtpEmailSender(
            NullLogger<SmtpEmailSender>.Instance,
            new HttpResiliencePipelineRegistry(),
            new SmtpHostGuard(
                Options.Create(new SmtpHostGuardOptions { AllowedInternalHosts = ["127.0.0.1"] }),
                (_, _) => Task.FromResult(Array.Empty<IPAddress>())
            )
        );
        var message = SentMessage
            .Queue(
                tenantId: Guid.NewGuid(),
                idempotencyKey: Guid.NewGuid().ToString("N"),
                subject: "Please sign",
                fromAddress: "no-reply@taxoffix.com",
                stream: EmailStream.Transactional,
                providerCode: "system-smtp",
                notificationLogId: null,
                correlationId: null,
                fromDisplayName: null,
                replyTo: null,
                templateKey: null,
                queuedAtUtc: DateTime.UtcNow
            )
            .Value;
        foreach (var address in recipients)
            message.AddRecipient(address, RecipientType.To, null);

        return sender.SendAsync(
            message,
            new RenderedContent("Please sign", "<p>1</p>", "1"),
            new ResolvedEmailProvider(
                "system-smtp",
                "127.0.0.1",
                relay.Port,
                false,
                null,
                null,
                "no-reply@taxoffix.com",
                "TaxOffix",
                60
            ),
            [],
            [],
            CancellationToken.None
        );
    }

    /// <summary>Relay SMTP mínimo en la propia máquina: responde a cada RCPT lo que diga la prueba.</summary>
    private sealed class FakeRelay : IAsyncDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly Func<string, string> _onRecipient;
        private readonly Task _loop;

        public FakeRelay(Func<string, string> onRecipient)
        {
            _onRecipient = onRecipient;
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _loop = ServeAsync();
        }

        public int Port { get; }
        public int Envelopes { get; private set; }
        public int Delivered { get; private set; }

        private async Task ServeAsync()
        {
            try
            {
                using var client = await _listener.AcceptTcpClientAsync();
                await using var stream = client.GetStream();
                using var reader = new StreamReader(stream, Encoding.ASCII);
                await using var writer = new StreamWriter(stream, Encoding.ASCII)
                {
                    NewLine = "\r\n",
                    AutoFlush = true,
                };
                await writer.WriteLineAsync("220 relay.test");
                while (await reader.ReadLineAsync() is { } line)
                {
                    if (line.StartsWith("MAIL", StringComparison.Ordinal))
                        Envelopes++;
                    if (line.StartsWith("DATA", StringComparison.Ordinal))
                    {
                        await writer.WriteLineAsync("354 go ahead");
                        while (await reader.ReadLineAsync() is { } body && body != ".") { }
                        Delivered++;
                    }
                    await writer.WriteLineAsync(
                        line.StartsWith("RCPT", StringComparison.Ordinal) ? _onRecipient(line) : "250 OK"
                    );
                }
            }
            catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException)
            {
                // El cliente cerró o terminó la prueba.
            }
        }

        public async ValueTask DisposeAsync()
        {
            _listener.Stop();
            await _loop;
        }
    }
}
