using BuildingBlocks.Common;
using BuildingBlocks.Messaging.AuthIntegrationEvents;
using BuildingBlocks.Results;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TaxVision.Notification.Application.Abstractions;
using TaxVision.Notification.Application.Common;
using TaxVision.Notification.Application.Consumers;
using TaxVision.Notification.Domain.Notifications;
using TaxVision.Notification.Tests.TestDoubles;

namespace TaxVision.Notification.Tests;

/// <summary>
/// CP-09 (D-91): la oficina se cerró. Cada cliente de su portal recibe un correo con la fecha hasta la que puede
/// entrar a descargar sus documentos y recibos, y el enlace de entrada del portal.
/// </summary>
public sealed class ClosedOfficePortalNoticeConsumerTests
{
    private static readonly DateTime EndsAt = new(2027, 1, 10, 15, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task The_client_gets_the_notice_with_the_end_date_and_the_portal_login()
    {
        var scribe = new CapturingScribe();
        var gateway = new CapturingGateway();
        var evt = Notice();

        await HandleAsync(evt, scribe, gateway);

        Assert.Equal(ClosedOfficePortalNoticeConsumer.EmailEventKey, scribe.EventKey);
        Assert.Equal(ScribeRenderAudience.Client, scribe.Audience);
        Assert.Equal("Cleo", scribe.Variables!["first_name"]);
        Assert.Equal("Acme Tax", scribe.Variables["office_name"]);
        Assert.Equal("https://acme.taxoffix.test/portal/client/auth/login", scribe.Variables["login_url"]);
        var endsOn = Assert.IsType<Dictionary<string, object?>>(scribe.Variables["access_until_date"]);
        Assert.Equal("2027-01-10", endsOn["$date"]);

        var sent = Assert.Single(gateway.Requests);
        Assert.Equal("cleo@client.test", sent.To);
        Assert.Equal(evt.TenantId, sent.TenantId);
        Assert.Equal(evt.EventId, sent.RelatedEventId);
        Assert.Equal(ClosedOfficePortalNoticeConsumer.TemplateKey, sent.TemplateKey);
    }

    [Fact]
    public async Task A_notice_without_an_address_sends_nothing()
    {
        var gateway = new CapturingGateway();

        await HandleAsync(Notice() with { Email = " " }, new CapturingScribe(), gateway);

        Assert.Empty(gateway.Requests);
    }

    private static ClosedOfficePortalNoticeRequestedIntegrationEvent Notice() =>
        new()
        {
            TenantId = Guid.NewGuid(),
            UserId = Guid.NewGuid(),
            Email = "cleo@client.test",
            FirstName = "Cleo",
            OfficeName = "Acme Tax",
            OfficeHost = "acme.taxoffix.test",
            AccessEndsAtUtc = EndsAt,
        };

    private static Task HandleAsync(
        ClosedOfficePortalNoticeRequestedIntegrationEvent evt,
        CapturingScribe scribe,
        CapturingGateway gateway
    ) =>
        ClosedOfficePortalNoticeConsumer.Handle(
            evt,
            gateway,
            scribe,
            FixedRecipientLocale.English,
            Options.Create(new PortalOptions()),
            new FixedCorrelationContext(),
            NullLogger<ClosedOfficePortalNoticeRequestedIntegrationEvent>.Instance,
            CancellationToken.None
        );

    private sealed class CapturingScribe : IScribeRenderClient
    {
        public string? EventKey { get; private set; }
        public ScribeRenderAudience? Audience { get; private set; }
        public IReadOnlyDictionary<string, object?>? Variables { get; private set; }

        public Task<Result<ScribeRenderedText>> RenderTextAsync(
            string eventKey,
            Guid tenantId,
            IReadOnlyDictionary<string, object?> variables,
            CancellationToken ct = default
        ) => ScribeTestDefaults.TextUnsupported();

        public Task<Result<ScribeRenderedEmail>> RenderAsync(
            string eventKey,
            Guid tenantId,
            IReadOnlyDictionary<string, object?> variables,
            CancellationToken ct = default
        ) => RenderAsync(eventKey, tenantId, variables, ScribeRenderAudience.Staff, ct);

        public Task<Result<ScribeRenderedEmail>> RenderAsync(
            string eventKey,
            Guid tenantId,
            IReadOnlyDictionary<string, object?> variables,
            ScribeRenderAudience audience,
            CancellationToken ct = default
        )
        {
            EventKey = eventKey;
            Audience = audience;
            Variables = variables;
            return Task.FromResult(Result.Success(new ScribeRenderedEmail("subject", "<p>body</p>", "body")));
        }
    }

    private sealed class CapturingGateway : IEmailDispatchGateway
    {
        public List<EmailDispatchRequest> Requests { get; } = [];

        public Task<EmailDispatchResult> QueueEmailAsync(EmailDispatchRequest request, CancellationToken ct = default)
        {
            Requests.Add(request);
            return Task.FromResult(
                new EmailDispatchResult(
                    Guid.NewGuid(),
                    Guid.NewGuid(),
                    NotificationDispatchAttemptStatus.Sent,
                    null,
                    null
                )
            );
        }
    }
}
