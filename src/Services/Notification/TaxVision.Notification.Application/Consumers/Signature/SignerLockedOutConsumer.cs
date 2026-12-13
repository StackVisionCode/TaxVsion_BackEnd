using System.Globalization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Common;
using BuildingBlocks.Messaging.SignatureIntegrationEvents;
using TaxVision.Notification.Application.Abstractions;
using TaxVision.Notification.Application.Common;
using TaxVision.Notification.Domain.Catalog;

namespace TaxVision.Notification.Application.Consumers.Signature;

/// <summary>
/// D-64 (SP-38): un firmante quedó bloqueado por demasiados intentos de PIN o de código. Avisa en la campana a quien
/// envió la solicitud y a quien administra las firmas (dueño incluido). Sin correo y sin datos del firmante.
/// Solo el intento que bloquea avisa; los que llegan durante el bloqueo no.
/// </summary>
public static class SignerLockedOutConsumer
{
    public static Task Handle(
        SignerPinFailedIntegrationEvent evt,
        NotificationDispatcher dispatcher,
        IRecipientResolver resolver,
        ICorrelationContext correlation,
        CancellationToken ct
    ) =>
        evt.LockedNow ? NotifyAsync(Lockout.Of(evt, "pin"), dispatcher, resolver, correlation, ct) : Task.CompletedTask;

    public static Task Handle(
        SignerVerificationFailedIntegrationEvent evt,
        NotificationDispatcher dispatcher,
        IRecipientResolver resolver,
        ICorrelationContext correlation,
        CancellationToken ct
    ) =>
        evt.LockedNow
            ? NotifyAsync(Lockout.Of(evt, "code"), dispatcher, resolver, correlation, ct)
            : Task.CompletedTask;

    private static async Task NotifyAsync(
        Lockout lockout,
        NotificationDispatcher dispatcher,
        IRecipientResolver resolver,
        ICorrelationContext correlation,
        CancellationToken ct
    )
    {
        using (correlation.Push(Correlation.From(lockout.CorrelationId, lockout.EventId)))
        {
            var admins = await OfficeAdminAlertSender.RecipientsAsync(
                lockout.TenantId,
                SignaturePermissions.RequestManage,
                resolver,
                ct
            );
            var recipients = admins.Append(lockout.SenderId).Where(id => id != Guid.Empty).Distinct().ToList();
            var until = lockout.LockedUntilUtc?.ToString("O", CultureInfo.InvariantCulture) ?? string.Empty;
            var content = new InAppContent(
                Params: new Dictionary<string, string> { ["method"] = lockout.Method, ["lockedUntil"] = until },
                ResourceId: lockout.SignatureRequestId.ToString(),
                GroupKey: $"signature:signer:{lockout.SignerId}:locked",
                FallbackTitle: "A signer was locked out",
                FallbackBody: "A signer entered the wrong PIN or code too many times and must wait before trying again."
            );
            foreach (var userId in recipients)
                await dispatcher.DispatchAsync(
                    new NotificationIntent(
                        NotificationKinds.SignatureSignerLockedOut,
                        lockout.TenantId,
                        new NotificationTarget(userId),
                        lockout.EventId,
                        lockout.SourceEventType,
                        lockout.OccurredOn,
                        correlation.CorrelationId,
                        InApp: content
                    ),
                    ct
                );
        }
    }

    private sealed record Lockout(
        Guid TenantId,
        Guid EventId,
        string? CorrelationId,
        DateTime OccurredOn,
        string SourceEventType,
        Guid SignatureRequestId,
        Guid SenderId,
        Guid SignerId,
        DateTime? LockedUntilUtc,
        string Method
    )
    {
        public static Lockout Of(SignerPinFailedIntegrationEvent evt, string method) =>
            new(
                evt.TenantId,
                evt.EventId,
                evt.CorrelationId,
                evt.OccurredOn,
                nameof(SignerPinFailedIntegrationEvent),
                evt.SignatureRequestId,
                evt.CreatedByUserId,
                evt.SignerId,
                evt.LockedUntilUtc,
                method
            );

        public static Lockout Of(SignerVerificationFailedIntegrationEvent evt, string method) =>
            new(
                evt.TenantId,
                evt.EventId,
                evt.CorrelationId,
                evt.OccurredOn,
                nameof(SignerVerificationFailedIntegrationEvent),
                evt.SignatureRequestId,
                evt.CreatedByUserId,
                evt.SignerId,
                evt.LockedUntilUtc,
                method
            );
    }
}
