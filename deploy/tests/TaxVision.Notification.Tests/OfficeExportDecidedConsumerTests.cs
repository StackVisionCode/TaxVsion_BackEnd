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

/// <summary>Respuesta de TaxOffix al pedido de exportación: correo a quien lo pidió, con el enlace de su oficina.</summary>
public sealed class OfficeExportDecidedConsumerTests
{
    private static readonly DateTime Until = new(2026, 12, 21, 15, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task A_release_says_until_when_and_links_to_the_office()
    {
        var scribe = new CapturingScribe();
        var gateway = new CapturingGateway();
        var evt = Decision() with { Released = true, ReleasedUntilUtc = Until };

        await HandleAsync(evt, scribe, gateway);

        Assert.Equal(OfficeExportDecidedConsumer.EmailEventKey, scribe.EventKey);
        Assert.Equal(ScribeRenderAudience.Staff, scribe.Audience);
        Assert.Equal(true, scribe.Variables!["released"]);
        Assert.NotNull(scribe.Variables["available_until"]);
        Assert.Equal("https://acme.taxoffix.test", scribe.Variables["office_url"]);
        var sent = Assert.Single(gateway.Requests);
        Assert.Equal("ana@acme.test", sent.To);
        Assert.Equal(evt.EventId, sent.RelatedEventId);
        Assert.Equal(OfficeExportDecidedConsumer.TemplateKey, sent.TemplateKey);
    }

    [Fact]
    public async Task A_decline_carries_its_reason_and_no_date()
    {
        var scribe = new CapturingScribe();

        await HandleAsync(Decision() with { DeclineReason = "LegalOrder" }, scribe, new CapturingGateway());

        Assert.Equal(false, scribe.Variables!["released"]);
        Assert.Null(scribe.Variables["available_until"]);
        Assert.Equal("LegalOrder", scribe.Variables["decline_reason"]);
    }

    [Fact]
    public async Task A_decision_without_an_address_sends_nothing()
    {
        var gateway = new CapturingGateway();

        await HandleAsync(Decision() with { Email = " " }, new CapturingScribe(), gateway);

        Assert.Empty(gateway.Requests);
    }

    private static OfficeExportDecidedIntegrationEvent Decision() =>
        new()
        {
            TenantId = Guid.NewGuid(),
            RequestId = Guid.NewGuid(),
            UserId = Guid.NewGuid(),
            Email = "ana@acme.test",
            FirstName = "Ana",
            OfficeName = "Acme Tax",
            OfficeHost = "acme.taxoffix.test",
            TicketNumber = "EX-1042",
            Released = false,
        };

    private static Task HandleAsync(
        OfficeExportDecidedIntegrationEvent evt,
        CapturingScribe scribe,
        CapturingGateway gateway
    ) =>
        OfficeExportDecidedConsumer.Handle(
            evt,
            gateway,
            scribe,
            FixedRecipientLocale.English,
            Options.Create(new PortalOptions()),
            new FixedCorrelationContext(),
            NullLogger<OfficeExportDecidedIntegrationEvent>.Instance,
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
