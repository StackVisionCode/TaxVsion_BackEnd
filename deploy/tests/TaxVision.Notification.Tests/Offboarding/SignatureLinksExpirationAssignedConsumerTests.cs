using BuildingBlocks.Messaging.SignatureIntegrationEvents;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Notification.Application.Abstractions;
using TaxVision.Notification.Application.Consumers.Signature;
using TaxVision.Notification.Domain.Catalog;
using TaxVision.Notification.Tests.TestDoubles;

namespace TaxVision.Notification.Tests.Offboarding;

/// <summary>SP-19 (D-98): la oficina se entera de que sus enlaces abiertos ahora vencen.</summary>
public sealed class SignatureLinksExpirationAssignedConsumerTests
{
    private static readonly Guid TenantId = OffboardingNoticeHarness.TenantId;
    private static readonly Guid SignatureAdmin = Guid.Parse("33333333-3333-4333-8333-333333333333");
    private static readonly DateTime ExpiresAt = new(2027, 1, 10, 0, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task The_signature_admins_hear_how_many_links_expire_and_when()
    {
        var harness = Harness(host: "manfer.taxoffix.io");

        await HandleAsync(harness, Event());

        Assert.Equal(new[] { SignatureAdmin }, harness.InAppRecipients);
        Assert.Equal(
            "signature.request.manage",
            Assert.Single(harness.Resolver.Audiences.OfType<ByPermission>()).PermissionCode
        );
        var row = Assert.Single(harness.InAppRows);
        Assert.Equal(NotificationKinds.SignatureLinksExpirationAssigned, row.Kind);
        Assert.Contains("3 signing links", row.FallbackBody);
        var render = Assert.Single(harness.Scribe.Calls);
        Assert.Equal(SignatureLinksExpirationAssignedConsumer.EmailEventKey, render.EventKey);
        Assert.Equal(3, render.Variables["request_count"]);
        Assert.Equal("https://manfer.taxoffix.io/signature", render.Variables["requests_url"]);
    }

    [Fact]
    public async Task Republished_with_another_event_id_does_not_repeat_the_email()
    {
        var harness = Harness();
        var evt = Event();

        await HandleAsync(harness, evt);
        await HandleAsync(harness, evt with { EventId = Guid.NewGuid() });

        Assert.Single(harness.Postmaster);
        // Campana agrupada: un solo aviso sin leer.
        Assert.Single(harness.InAppRows.Select(row => row.GroupKey).Distinct());
    }

    private static OffboardingNoticeHarness Harness(string? host = null) =>
        new(
            active: [SignatureAdmin],
            byPermission: new Dictionary<string, IReadOnlyList<Guid>>
            {
                ["signature.request.manage"] = [SignatureAdmin],
            },
            host: host
        );

    private static SignatureLinksExpirationAssignedIntegrationEvent Event() =>
        new()
        {
            TenantId = TenantId,
            CorrelationId = "corr-signature",
            RequestCount = 3,
            ExpiresAtUtc = ExpiresAt,
            AudiencePermission = "signature.request.manage",
        };

    private static Task HandleAsync(
        OffboardingNoticeHarness harness,
        SignatureLinksExpirationAssignedIntegrationEvent evt
    ) =>
        SignatureLinksExpirationAssignedConsumer.Handle(
            evt,
            harness.Sender,
            harness.Correlation,
            NullLogger<SignatureLinksExpirationAssignedIntegrationEvent>.Instance,
            CancellationToken.None
        );
}
