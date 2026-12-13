using BuildingBlocks.Messaging.EmailIntegrationEvents;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Postmaster.Application.Abstractions;
using TaxVision.Postmaster.Application.Providers;
using TaxVision.Postmaster.Application.Sending.Commands.DispatchSentMessage;
using TaxVision.Postmaster.Domain.Providers;
using TaxVision.Postmaster.Domain.Sending;

namespace TaxVision.Postmaster.Tests.Consumers;

/// <summary>
/// CA-18 (D-100): si el proveedor principal falla por algo pasajero o de la cuenta, el mismo correo sale por el de
/// respaldo. Un solo SentMessage, los dos intentos a la vista y ningún envío doble. Sin respaldo, como antes.
/// </summary>
public sealed class SystemProviderFailoverTests
{
    private static readonly ResolvedEmailProvider Primary = new(
        "system-smtp",
        "mail.smtp2go.com",
        587,
        true,
        null,
        null,
        "no-reply@taxoffix.com",
        "TaxOffix",
        60
    );

    private static readonly ResolvedEmailProvider Backup = new(
        "backup-smtp",
        "smtp.backup.example",
        587,
        true,
        null,
        null,
        "no-reply@taxoffix.com",
        "TaxOffix",
        60
    );

    private static NotificationsEmailSendRequestedIntegrationEvent CreateEvent() =>
        new()
        {
            TenantId = Guid.NewGuid(),
            CorrelationId = "corr-1",
            NotificationLogId = Guid.NewGuid(),
            DispatchAttemptId = Guid.NewGuid(),
            IdempotencyKey = Guid.NewGuid().ToString("N"),
            To = "cliente@example.com",
            Subject = "Your code",
            HtmlBody = "<p>123456</p>",
            TextBody = "123456",
            TemplateKey = "auth.otp_code",
            RequiredProviderScope = nameof(ProviderScope.System),
            LogoScope = "System",
            Stream = "Transactional",
        };

    private static SendResult Failed(ProviderFailureKind? kind) =>
        new(false, null, "421 Service not available", [], ProviderFailure: kind);

    private sealed class Harness
    {
        public FakeEmailSender Sender { get; } = new();
        public FakeSentMessageRepository SentMessages { get; } = new();
        public FakeMessageBus Bus { get; } = new();
        public List<string> SentVia { get; } = [];

        public FakeProviderResolver Resolver { get; } =
            new()
            {
                ResolveReturnValue = new ResolveResult(
                    ProviderResolutionStatus.Resolved,
                    Primary,
                    null,
                    ProviderScope.System
                ),
            };

        public Harness(Func<ResolvedEmailProvider, SendResult> send, bool withBackup = true)
        {
            Resolver.BackupReturnValue = withBackup ? Backup : null;
            Sender.OnSendVia = provider =>
            {
                SentVia.Add(provider.ProviderCode);
                return send(provider);
            };
        }

        public Task HandleAsync(NotificationsEmailSendRequestedIntegrationEvent evt) =>
            EmailSendPipeline.RunAsync(
                evt,
                new FakeIdempotencyGuard(),
                Resolver,
                new FakeConnectedMailboxResolver(),
                new FakeSuppressionListRepository(),
                new FakeEmailProviderRateLimiter(),
                Sender,
                new FakeConnectedMailboxSender(),
                new FakeInlineAssetFetcher(),
                new FakeOutboundAttachmentFetcher(),
                SentMessages,
                new FakeTenantDirectoryRepository(),
                new FakeUnitOfWork(),
                new FakeCorrelationContext(),
                Bus,
                NullLogger.Instance,
                CancellationToken.None,
                new Wolverine.Envelope { Attempts = 1 }
            );
    }

    [Theory]
    [InlineData(ProviderFailureKind.Transient)]
    [InlineData(ProviderFailureKind.Account)]
    public async Task A_failing_primary_sends_the_same_message_through_the_backup(ProviderFailureKind kind)
    {
        var harness = new Harness(provider =>
            provider.ProviderCode == Primary.ProviderCode
                ? Failed(kind)
                : new SendResult(true, "backup-msg-1", null, [])
        );

        await harness.HandleAsync(CreateEvent());

        var message = Assert.Single(harness.SentMessages.Added);
        Assert.Equal(["system-smtp", "backup-smtp"], harness.SentVia);
        Assert.Equal(SentMessageStatus.Sent, message.Status);
        Assert.Equal("backup-smtp", message.ProviderCode);
        Assert.Collection(
            message.DeliveryAttempts,
            first =>
            {
                Assert.Equal("system-smtp", first.ProviderCode);
                Assert.False(first.Succeeded);
            },
            second =>
            {
                Assert.Equal("backup-smtp", second.ProviderCode);
                Assert.True(second.Succeeded);
            }
        );
        Assert.Contains(message.Events, e => e.EventType == SentMessageEventType.Failover);
        Assert.IsType<PostmasterEmailDeliverySucceededIntegrationEvent>(Assert.Single(harness.Bus.Published));
    }

    [Fact]
    public async Task Without_a_backup_the_failure_stays_as_before()
    {
        var harness = new Harness(_ => Failed(ProviderFailureKind.Transient), withBackup: false);

        await harness.HandleAsync(CreateEvent());

        var message = Assert.Single(harness.SentMessages.Added);
        Assert.Equal(["system-smtp"], harness.SentVia);
        Assert.Equal(SentMessageStatus.Failed, message.Status);
        Assert.DoesNotContain(message.Events, e => e.EventType == SentMessageEventType.Failover);
    }

    [Fact]
    public async Task A_failure_that_is_not_the_provider_fault_does_not_switch()
    {
        var harness = new Harness(_ => Failed(kind: null));

        await harness.HandleAsync(CreateEvent());

        Assert.Equal(["system-smtp"], harness.SentVia);
        Assert.Equal(SentMessageStatus.Failed, Assert.Single(harness.SentMessages.Added).Status);
    }

    [Fact]
    public async Task An_unreachable_primary_switches_to_the_backup()
    {
        var harness = new Harness(provider =>
            provider.ProviderCode == Primary.ProviderCode
                ? throw new EmailProviderUnreachableException("system-smtp", new IOException("refused"))
                : new SendResult(true, "backup-msg-1", null, [])
        );

        await harness.HandleAsync(CreateEvent());

        var message = Assert.Single(harness.SentMessages.Added);
        Assert.Equal(SentMessageStatus.Sent, message.Status);
        Assert.Equal("backup-smtp", message.ProviderCode);
    }

    [Fact]
    public async Task An_unreachable_primary_without_a_backup_fails_as_before()
    {
        var harness = new Harness(
            _ => throw new EmailProviderUnreachableException("system-smtp", new IOException("refused")),
            withBackup: false
        );

        await Assert.ThrowsAsync<EmailProviderUnreachableException>(() => harness.HandleAsync(CreateEvent()));
    }

    [Fact]
    public async Task A_repeated_delivery_after_the_switch_does_not_send_again()
    {
        var harness = new Harness(provider =>
            provider.ProviderCode == Primary.ProviderCode
                ? Failed(ProviderFailureKind.Transient)
                : new SendResult(true, "backup-msg-1", null, [])
        );
        var evt = CreateEvent();
        await harness.HandleAsync(evt);
        var message = Assert.Single(harness.SentMessages.Added);

        await EmailSendPipeline.DispatchAsync(
            new DispatchSentMessageCommand(
                message.Id,
                evt.TenantId,
                evt.IdempotencyKey,
                DeliveryLane.SystemProvider,
                evt,
                null
            ),
            harness.SentMessages,
            harness.Resolver,
            new FakeEmailProviderRateLimiter(),
            harness.Sender,
            new FakeConnectedMailboxSender(),
            new FakeInlineAssetFetcher(),
            new FakeOutboundAttachmentFetcher(),
            new FakeTenantDirectoryRepository(),
            new FakeCorrelationContext(),
            harness.Bus,
            NullLogger.Instance,
            CancellationToken.None
        );

        Assert.Equal(2, harness.SentVia.Count);
    }
}
