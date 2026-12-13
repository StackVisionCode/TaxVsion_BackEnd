using TaxVision.Postmaster.Domain.Sending;

namespace TaxVision.Postmaster.Tests.Domain;

/// <summary>CA-18 (D-100): el cambio al proveedor de respaldo queda en el historial del mismo correo.</summary>
public sealed class SentMessageFailoverTests
{
    private static SentMessage Sending()
    {
        var message = SentMessage
            .Queue(
                tenantId: Guid.NewGuid(),
                idempotencyKey: Guid.NewGuid().ToString("N"),
                subject: "Your code",
                fromAddress: "no-reply@taxoffix.com",
                stream: EmailStream.Transactional,
                providerCode: "system-smtp",
                notificationLogId: null,
                correlationId: null,
                fromDisplayName: "TaxOffix",
                replyTo: null,
                templateKey: null,
                queuedAtUtc: DateTime.UtcNow
            )
            .Value;
        message.AddRecipient("cliente@example.com", RecipientType.To, null);
        message.MarkAsSending();
        return message;
    }

    [Fact]
    public void Switching_keeps_the_failed_primary_attempt_and_records_the_change()
    {
        var message = Sending();

        var result = message.SwitchToBackupProvider(
            "421 Service not available",
            "backup-smtp",
            "No-Reply@Backup.example",
            DateTime.UtcNow
        );

        Assert.True(result.IsSuccess);
        Assert.Equal("backup-smtp", message.ProviderCode);
        Assert.Equal("no-reply@backup.example", message.FromAddress);
        var attempt = Assert.Single(message.DeliveryAttempts);
        Assert.Equal("system-smtp", attempt.ProviderCode);
        Assert.False(attempt.Succeeded);
        var failover = Assert.Single(message.Events, e => e.EventType == SentMessageEventType.Failover);
        Assert.Contains("system-smtp", failover.Reason);
        Assert.Contains("backup-smtp", failover.Reason);
    }

    [Fact]
    public void Switching_to_the_same_provider_is_rejected()
    {
        var message = Sending();

        var result = message.SwitchToBackupProvider("421", "system-smtp", "no-reply@taxoffix.com", DateTime.UtcNow);

        Assert.True(result.IsFailure);
        Assert.Empty(message.DeliveryAttempts);
    }

    [Fact]
    public void A_message_already_sent_cannot_switch()
    {
        var message = Sending();
        message.MarkAsSent("id-1", DateTime.UtcNow);

        var result = message.SwitchToBackupProvider("421", "backup-smtp", "no-reply@taxoffix.com", DateTime.UtcNow);

        Assert.True(result.IsFailure);
        Assert.Equal("system-smtp", message.ProviderCode);
    }
}
