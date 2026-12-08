using BuildingBlocks.Messaging.EmailIntegrationEvents;
using BuildingBlocks.Tenancy;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Postmaster.Application.Abstractions;
using TaxVision.Postmaster.Application.Providers;
using TaxVision.Postmaster.Application.Sending;
using TaxVision.Postmaster.Domain.Providers;

namespace TaxVision.Postmaster.Tests.Consumers;

/// <summary>
/// El logo se descarga con el dueño que dice Scribe, no con el carril de envío: un correo de firma sale por el
/// sistema y lleva el logo de la oficina.
/// </summary>
public sealed class InlineLogoOwnerTests
{
    private static readonly Guid Office = Guid.NewGuid();

    [Fact]
    public async Task The_office_logo_is_fetched_as_the_office_when_the_email_leaves_through_the_system()
    {
        var fetcher = await SendAsync("System", Logo(Office));

        Assert.Equal([Office], fetcher.RequestedTenantIds);
    }

    [Fact]
    public async Task The_platform_logo_is_fetched_as_the_platform_when_the_email_prefers_the_office()
    {
        var fetcher = await SendAsync("TenantPreferred", Logo(PlatformTenant.Id));

        Assert.Equal([PlatformTenant.Id], fetcher.RequestedTenantIds);
    }

    [Fact]
    public async Task An_event_without_owner_keeps_the_previous_rule()
    {
        Assert.Equal([PlatformTenant.Id], (await SendAsync("System", Logo(null))).RequestedTenantIds);
        Assert.Equal([Office], (await SendAsync("Tenant", Logo(null))).RequestedTenantIds);
    }

    [Fact]
    public async Task The_file_of_another_office_is_never_requested()
    {
        var other = Guid.NewGuid();

        var fetcher = await SendAsync("Tenant", Logo(other));

        Assert.DoesNotContain(other, fetcher.RequestedTenantIds);
    }

    [Fact]
    public async Task Images_of_both_owners_are_fetched_each_with_its_own()
    {
        var fetcher = await SendAsync("System", Logo(Office), Logo(PlatformTenant.Id, "badge"));

        Assert.Equal(2, fetcher.RequestedTenantIds.Count);
        Assert.Contains(Office, fetcher.RequestedTenantIds);
        Assert.Contains(PlatformTenant.Id, fetcher.RequestedTenantIds);
    }

    private static EmailInlineAssetReference Logo(Guid? owner, string contentId = "logo-header") =>
        new(contentId, Guid.NewGuid(), "image/png", 65_860, owner);

    private static async Task<FakeInlineAssetFetcher> SendAsync(
        string logoScope,
        params EmailInlineAssetReference[] assets
    )
    {
        var fetcher = new FakeInlineAssetFetcher();
        var sender = new FakeEmailSender { SendReturnValue = new SendResult(true, "provider-msg-1", null, []) };
        await EmailSendPipeline.RunAsync(
            new NotificationsEmailSendRequestedIntegrationEvent
            {
                TenantId = Office,
                CorrelationId = "corr-logo",
                NotificationLogId = Guid.NewGuid(),
                DispatchAttemptId = Guid.NewGuid(),
                IdempotencyKey = Guid.NewGuid().ToString("N"),
                To = "client@example.com",
                Subject = "You have a pending signature",
                HtmlBody = "<img src=\"cid:logo-header\">",
                TextBody = null,
                TemplateKey = "sig.invitation.v1",
                RequiredProviderScope = "System",
                LogoScope = logoScope,
                Stream = "Transactional",
                InlineAssets = assets,
            },
            new FakeIdempotencyGuard(),
            new FakeProviderResolver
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
                        "no-reply@test.com",
                        "T",
                        60
                    ),
                    null
                ),
            },
            new FakeConnectedMailboxResolver(),
            new FakeSuppressionListRepository(),
            new FakeEmailProviderRateLimiter(),
            sender,
            new FakeConnectedMailboxSender(),
            fetcher,
            new FakeOutboundAttachmentFetcher(),
            new FakeSentMessageRepository(),
            new FakeTenantDirectoryRepository(),
            new FakeUnitOfWork(),
            new FakeCorrelationContext(),
            new FakeMessageBus(),
            NullLogger.Instance,
            CancellationToken.None
        );
        Assert.Equal(assets.Length, sender.LastInlineAssets!.Count);
        return fetcher;
    }
}
