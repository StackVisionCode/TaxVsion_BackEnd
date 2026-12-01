using BuildingBlocks.Common;
using BuildingBlocks.Messaging.SignatureIntegrationEvents;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Notification.Application.Consumers.Signature;
using TaxVision.Notification.Tests.Lifecycle;
using TaxVision.Notification.Tests.TestDoubles;

namespace TaxVision.Notification.Tests;

/// <summary>
/// F7: el aviso de verificación por cuestionario (KBA) ya no se arma en código fuera de Scribe: se renderiza con su
/// plantilla sembrada, sobre el layout de la plataforma, como el resto de los correos.
/// </summary>
public sealed class SignerKbaChallengeEmailTests
{
    [Fact]
    public async Task Kba_branch_renders_through_scribe_with_the_base_layout()
    {
        var scribe = new RecordingScribeRenderClient();
        var gateway = new RecordingEmailGateway();
        var evt = new SignerVerificationChallengeIssuedIntegrationEvent
        {
            TenantId = Guid.NewGuid(),
            SignatureRequestId = Guid.NewGuid(),
            SignerId = Guid.NewGuid(),
            Method = "KbaQuiz",
            DeliveryAddress = "signer@example.com",
            PlaintextAnswer = string.Empty,
            SignerFullName = "Alex Signer",
            SignerLanguage = "Es",
            ExpiresAtUtc = DateTime.UtcNow.AddMinutes(10),
        };

        await SignerVerificationChallengeIssuedConsumer.Handle(
            evt,
            gateway,
            scribe,
            new NoSms(),
            new RecordingNotificationLogs(),
            new CountingUnitOfWork(),
            new FixedCorrelationContext(),
            TestPlatform.Settings,
            NullLogger<SignerVerificationChallengeIssuedIntegrationEvent>.Instance,
            CancellationToken.None
        );

        Assert.Equal("sig.kba_challenge_issued.v1", scribe.LastEventKey);
        Assert.Equal("Alex Signer", scribe.LastVariables["full_name"]);
        Assert.Equal("Es", scribe.LastVariables["language"]);
        Assert.Equal("signer@example.com", Assert.Single(gateway.Queued).To);
    }

    private sealed class NoSms : TaxVision.Notification.Application.Abstractions.ISmsSender
    {
        public Task<BuildingBlocks.Results.Result> SendAsync(
            string phoneNumber,
            string text,
            CancellationToken ct,
            string? templateKey,
            string? idempotencyToken,
            string? sourceRef = null
        ) => Task.FromResult(BuildingBlocks.Results.Result.Success());
    }
}
