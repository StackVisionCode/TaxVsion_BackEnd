using BuildingBlocks.Messaging.EmailIntegrationEvents;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Postmaster.Application.Abstractions;
using TaxVision.Postmaster.Application.Providers;
using TaxVision.Postmaster.Domain.Providers;
using TaxVision.Postmaster.Domain.Sending;

namespace TaxVision.Postmaster.Tests.Consumers;

internal sealed class SenderPolicyHarness
{
    public FakeProviderResolver ProviderResolver { get; } =
        new()
        {
            ResolveReturnValue = new ResolveResult(
                ProviderResolutionStatus.Resolved,
                new ResolvedEmailProvider(
                    "system-smtp",
                    "localhost",
                    1025,
                    false,
                    null,
                    null,
                    "no-reply@taxvision.com",
                    "TaxVision",
                    60
                ),
                null,
                ProviderScope.System
            ),
        };

    public FakeConnectedMailboxResolver MailboxResolver { get; } = new();
    public FakeEmailSender Sender { get; } = new();
    public FakeConnectedMailboxSender MailboxSender { get; } = new();
    public FakeTenantDirectoryRepository TenantDirectory { get; } = new();
    public FakeModulesReader Modules { get; } = new();

    public void ConnectOfficeMailbox() =>
        MailboxResolver.ResolveReturnValue = new MailboxResolveResult(
            MailboxResolutionStatus.Resolved,
            new ResolvedMailbox(Guid.NewGuid(), "gmail", "oficina@gmail.com", null),
            null
        );

    public static NotificationsEmailSendRequestedIntegrationEvent Event(string? policy, string scope) =>
        new()
        {
            TenantId = Guid.NewGuid(),
            CorrelationId = "corr-1",
            NotificationLogId = Guid.NewGuid(),
            DispatchAttemptId = Guid.NewGuid(),
            IdempotencyKey = Guid.NewGuid().ToString("N"),
            To = "cliente@example.com",
            Subject = "Firma",
            HtmlBody = "<p>Firma</p>",
            TextBody = "Firma",
            TemplateKey = "sig.invitation.v1",
            RequiredProviderScope = scope,
            LogoScope = "Tenant",
            Stream = "Transactional",
            ReplyTo = "maria@oficina.example",
            SenderPolicy = policy,
        };

    public Task HandleAsync(NotificationsEmailSendRequestedIntegrationEvent evt) =>
        EmailSendPipeline.RunAsync(
            evt,
            new FakeIdempotencyGuard(),
            ProviderResolver,
            MailboxResolver,
            new FakeSuppressionListRepository(),
            new FakeEmailProviderRateLimiter(),
            Sender,
            MailboxSender,
            new FakeInlineAssetFetcher(),
            new FakeOutboundAttachmentFetcher(),
            new FakeSentMessageRepository(),
            TenantDirectory,
            new FakeUnitOfWork(),
            new FakeCorrelationContext(),
            new FakeMessageBus(),
            NullLogger.Instance,
            CancellationToken.None,
            new Wolverine.Envelope { Attempts = 1 },
            Modules
        );
}
