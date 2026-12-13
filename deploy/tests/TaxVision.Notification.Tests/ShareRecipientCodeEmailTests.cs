using System.Security.Cryptography;
using BuildingBlocks.Common;
using BuildingBlocks.Infrastructure.Security;
using BuildingBlocks.Messaging.ClientFormsIntegrationEvents;
using BuildingBlocks.Messaging.CloudStorageIntegrationEvents;
using BuildingBlocks.Results;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TaxVision.Notification.Application.Abstractions;
using TaxVision.Notification.Application.Common;
using TaxVision.Notification.Application.Consumers;
using TaxVision.Notification.Domain.Notifications;

namespace TaxVision.Notification.Tests;

/// <summary>SP-06: el código del destinatario externo llega cifrado y solo sale si abre con su atadura.</summary>
public sealed class ShareRecipientCodeEmailTests
{
    private static readonly IProtectedPayloadCodec Codec = new JsonProtectedPayloadCodec(
        new AesGcmRotatingSecretProtector(
            Options.Create(
                new RotatingSecretProtectionOptions
                {
                    MasterKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
                }
            )
        )
    );

    [Fact]
    public async Task Sends_the_opened_code_to_the_recipient()
    {
        var tenantId = Guid.NewGuid();
        var challengeId = Guid.NewGuid();
        var evt = Event(tenantId, challengeId, ShareRecipientCodeSchemas.Binding(tenantId, challengeId));
        var scribe = new CapturingScribe();
        var gateway = new CapturingGateway();

        await HandleAsync(evt, scribe, gateway);

        var request = Assert.Single(gateway.Requests);
        Assert.Equal("client@example.com", request.To);
        var render = Assert.Single(scribe.Rendered);
        Assert.Equal("storage.share_code.v1", render.EventKey);
        Assert.Equal("123456", render.Variables["code"]);
        Assert.Equal("Es", render.Variables["language"]);
    }

    [Fact]
    public async Task A_code_sealed_for_another_challenge_is_not_sent()
    {
        var tenantId = Guid.NewGuid();
        var evt = Event(tenantId, Guid.NewGuid(), ShareRecipientCodeSchemas.Binding(tenantId, Guid.NewGuid()));
        var gateway = new CapturingGateway();

        await HandleAsync(evt, new CapturingScribe(), gateway);

        Assert.Empty(gateway.Requests);
    }

    private static ShareRecipientCodeRequestedIntegrationEvent Event(
        Guid tenantId,
        Guid challengeId,
        ProtectedPayloadBinding sealedWith
    ) =>
        new()
        {
            EventId = Guid.NewGuid(),
            TenantId = tenantId,
            ShareLinkId = Guid.NewGuid(),
            ChallengeId = challengeId,
            ExpiresAtUtc = DateTime.UtcNow.AddMinutes(10),
            Payload = Codec.Protect(
                ShareRecipientCodeSchemas.Code,
                sealedWith,
                new ShareRecipientCodePayload("client@example.com", "123456", "Es")
            ),
        };

    private static Task HandleAsync(
        ShareRecipientCodeRequestedIntegrationEvent evt,
        CapturingScribe scribe,
        CapturingGateway gateway
    ) =>
        ShareRecipientCodeRequestedConsumer.Handle(
            evt,
            Codec,
            gateway,
            scribe,
            new Correlation(),
            NullLogger<ShareRecipientCodeRequestedIntegrationEvent>.Instance,
            CancellationToken.None
        );

    private sealed record Render(string EventKey, IReadOnlyDictionary<string, object?> Variables);

    private sealed class CapturingScribe : IScribeRenderClient
    {
        public List<Render> Rendered { get; } = [];

        public Task<Result<ScribeRenderedText>> RenderTextAsync(
            string eventKey,
            Guid tenantId,
            IReadOnlyDictionary<string, object?> variables,
            CancellationToken ct = default
        ) => TestDoubles.ScribeTestDefaults.TextUnsupported();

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
            Rendered.Add(new Render(eventKey, variables));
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

    private sealed class Correlation : ICorrelationContext
    {
        public string CorrelationId { get; private set; } = "test";

        public void Set(string correlationId) => CorrelationId = correlationId;

        public IDisposable Push(string correlationId)
        {
            CorrelationId = correlationId;
            return new Scope();
        }

        private sealed class Scope : IDisposable
        {
            public void Dispose() { }
        }
    }
}
