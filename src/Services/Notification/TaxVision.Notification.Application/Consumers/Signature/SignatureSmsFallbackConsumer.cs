using BuildingBlocks.Common;
using BuildingBlocks.Messaging.SignatureIntegrationEvents;
using Microsoft.Extensions.Logging;
using TaxVision.Notification.Application.Abstractions;
using TaxVision.Notification.Application.Common;
using TaxVision.Notification.Domain.Notifications;
using Wolverine;

namespace TaxVision.Notification.Application.Consumers.Signature;

/// <summary>
/// Un firmante que pidió SMS y respondió STOP se quedaba sin invitación, sin recordatorio y sin su copia
/// firmada. Cada aviso por SMS programa una revisión y, si el SMS no salió, se manda por correo.
/// </summary>
public static class SignatureSmsFallbackConsumer
{
    private const string Sms = "Sms";

    public static Task Handle(SignerInvitedIntegrationEvent evt, ISignatureSmsFallbackScheduler scheduler) =>
        UsesSms(evt.PreferredChannel, evt.PhoneE164, evt.Email)
            ? ScheduleAsync(new SignatureSmsFallbackDue(evt.PhoneE164!, 0, Invitation: evt), scheduler)
            : Task.CompletedTask;

    public static Task Handle(
        SignatureRequestReminderDueIntegrationEvent evt,
        ISignatureSmsFallbackScheduler scheduler
    ) =>
        UsesSms(evt.PreferredChannel, evt.PhoneE164, evt.Email)
            ? ScheduleAsync(new SignatureSmsFallbackDue(evt.PhoneE164!, 0, Reminder: evt), scheduler)
            : Task.CompletedTask;

    public static Task Handle(
        SignedDocumentsDeliveryReadyIntegrationEvent evt,
        ISignatureSmsFallbackScheduler scheduler
    ) =>
        UsesSms(evt.Signer.PreferredChannel, evt.Signer.PhoneE164, evt.Signer.Email)
            ? ScheduleAsync(new SignatureSmsFallbackDue(evt.Signer.PhoneE164!, 0, Delivery: evt), scheduler)
            : Task.CompletedTask;

    public static async Task Handle(
        SignatureSmsFallbackDue check,
        INotificationLogStatusRepository logs,
        ISignatureSmsFallbackScheduler scheduler,
        IMessageBus bus,
        ICorrelationContext correlation,
        ILogger<SignatureSmsFallbackDue> logger,
        CancellationToken ct
    )
    {
        var source = check.Source;
        using (correlation.Push(Correlation.From(source.CorrelationId, source.EventId)))
        {
            var log = await logs.FindByRelatedEventAsync(
                source.TenantId,
                source.EventId,
                check.Kind,
                NotificationChannel.Sms,
                check.Phone,
                ct
            );

            // Sin fila todavía: el SMS sigue en curso; si a la última no aparece, es que no se mandó.
            var notSent = log is { Status: NotificationStatus.Skipped or NotificationStatus.Failed };
            if (notSent || (log is null && check.IsLastAttempt))
            {
                logger.LogInformation("Signature SMS {EventId} was not sent; using email instead.", source.EventId);
                await bus.PublishAsync(check.ByEmail());
                return;
            }

            if (log is { Status: NotificationStatus.Delivered } || check.IsLastAttempt)
                return;
            await ScheduleAsync(check with { Attempt = check.Attempt + 1 }, scheduler);
        }
    }

    private static Task ScheduleAsync(SignatureSmsFallbackDue check, ISignatureSmsFallbackScheduler scheduler) =>
        scheduler.ScheduleAsync(check, SignatureSmsFallbackDue.Delays[check.Attempt]);

    /// <summary>Sin correo no hay a dónde más mandarlo.</summary>
    private static bool UsesSms(string? channel, string? phone, string? email) =>
        string.Equals(channel, Sms, StringComparison.OrdinalIgnoreCase)
        && !string.IsNullOrWhiteSpace(phone)
        && !string.IsNullOrWhiteSpace(email);
}
