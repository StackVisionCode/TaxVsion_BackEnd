using System.Globalization;
using BuildingBlocks.Messaging.CommunicationIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using Microsoft.Extensions.Logging;
using TaxVision.Notification.Application.Abstractions;
using TaxVision.Notification.Application.Common;
using TaxVision.Notification.Domain.Catalog;
using TaxVision.Notification.Domain.Notifications;

namespace TaxVision.Notification.Application.Consumers.Communication;

/// <summary>
/// Envía el timbre a Android (FCM solo con datos) y iPhone (VoIP), y lo apaga en Android. No mira las preferencias de
/// avisos: una llamada siempre suena, salvo usuario inactivo o sin permiso de llamadas. El contenido lleva solo ids;
/// el nombre de quien llama lo pide la app con su sesión.
/// </summary>
public sealed class CallRinger(
    ICallDeviceReader callDevices,
    IPushDeviceTokenRepository devices,
    IPushSender pushSender,
    IVoipPushSender voipSender,
    INotificationLogRepository logs,
    IPushAttemptRecorder attempts,
    NotificationDeliveryGate gate,
    IRecipientResolver recipients,
    INotificationDispatchMetrics metrics,
    IUnitOfWork unitOfWork,
    TimeProvider clock,
    ILogger<CallRinger> logger
)
{
    private const string Kind = NotificationKinds.CommunicationCallIncoming;
    private const string PushChannel = nameof(NotificationChannel.Push);

    // Un proveedor colgado no retiene el carril: se corta y se reintenta mientras siga sonando.
    private static readonly TimeSpan SendTimeout = TimeSpan.FromSeconds(8);

    // Pasado esto, la app ya apagó el timbre por su cuenta.
    private static readonly TimeSpan StopLifetime = TimeSpan.FromSeconds(60);

    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    /// <summary>Lanza si algún dispositivo falló de forma transitoria; el reintento salta los que ya sonaron.</summary>
    public async Task RingAsync(CallStartedIntegrationEvent call, CancellationToken ct)
    {
        if (CallRingWindow.Remaining(call, Now) <= TimeSpan.Zero)
            return;
        var targets = await callDevices.ListRingingAsync(call.TenantId, call.CalleeUserId, ct);
        if (targets.Count == 0 || !await CanRingAsync(call, ct))
            return;

        // El DbContext no admite consultas en paralelo: primero se descartan los ya avisados.
        var pending = new List<PushDeviceToken>(targets.Count);
        foreach (var device in targets)
            if (!await WasRungAsync(call, device, ct))
                pending.Add(device);

        var results = await Task.WhenAll(pending.Select(device => RingDeviceAsync(call, device, ct)));
        await RevokeInvalidAsync(call.TenantId, pending, results, ct);
        ThrowIfTransient(results);
    }

    /// <summary>Solo Android: iOS exige mostrar una llamada por cada push VoIP, así que nunca se usa para apagar.</summary>
    public async Task StopAsync(StopCallRinging stop, CancellationToken ct)
    {
        var remaining = StopLifetime - (Now - stop.OccurredAtUtc);
        if (remaining <= TimeSpan.Zero)
            return;
        var targets = (await callDevices.ListRingingAsync(stop.TenantId, stop.CalleeUserId, ct))
            .Where(device => device.Platform == PushPlatform.Fcm)
            .ToList();
        if (targets.Count == 0)
            return;

        var data = new Dictionary<string, string>
        {
            ["type"] = "call.stopped",
            ["callId"] = stop.CallId.ToString(),
            ["reason"] = stop.Reason,
            ["tenantId"] = stop.TenantId.ToString(),
            ["recipientUserId"] = stop.CalleeUserId.ToString(),
        };
        var timeToLive = TimeSpan.FromSeconds(Math.Ceiling(remaining.TotalSeconds));
        var results = await Task.WhenAll(
            targets.Select(device =>
                SendAsync(device, token => pushSender.SendAsync(Android(device, data, timeToLive), token), ct)
            )
        );
        await RevokeInvalidAsync(stop.TenantId, targets, results, ct);
        ThrowIfTransient(results);
    }

    private async Task<bool> CanRingAsync(CallStartedIntegrationEvent call, CancellationToken ct)
    {
        if (
            !await gate.IsRecipientInactiveAsync(call.TenantId, call.CalleeUserId, Kind, NotificationChannel.Push, ct)
            && await CallRecipients.CanReceiveAsync(call.TenantId, call.CalleeUserId, recipients, ct)
        )
            return true;
        metrics.RecordNoRecipient(Kind, PushChannel);
        return false;
    }

    private async Task<bool> WasRungAsync(
        CallStartedIntegrationEvent call,
        PushDeviceToken device,
        CancellationToken ct
    ) =>
        PushAttemptState.MayHaveBeenSent(
            await logs.GetByRelatedEventAsync(
                call.TenantId,
                call.EventId,
                Kind,
                NotificationChannel.Push,
                NotificationRecipient.ForDevice(call.CalleeUserId, device.Id).Value,
                ct
            ),
            Now
        );

    private async Task<Result> RingDeviceAsync(
        CallStartedIntegrationEvent call,
        PushDeviceToken device,
        CancellationToken ct
    )
    {
        var created = NotificationLog.Create(
            call.TenantId,
            NotificationChannel.Push,
            NotificationRecipient.ForDevice(call.CalleeUserId, device.Id),
            "Incoming call",
            Kind,
            call.EventId,
            call.CorrelationId,
            Kind
        );
        if (created.IsFailure)
            return Result.Failure(created.Error);
        var logId = created.Value.Id;
        await attempts.RecordAttemptAsync(created.Value, ct);

        var result = await SendAsync(device, token => SendRingAsync(call, device, token), ct);
        if (result.IsSuccess)
        {
            await attempts.RecordSentAsync(call.TenantId, logId, CancellationToken.None);
            metrics.RecordSent(Kind, PushChannel);
            return result;
        }
        await attempts.RecordFailedAsync(call.TenantId, logId, result.Error.Message, CancellationToken.None);
        metrics.RecordFailed(Kind, PushChannel);
        return result;
    }

    private Task<Result> SendRingAsync(CallStartedIntegrationEvent call, PushDeviceToken device, CancellationToken ct)
    {
        var expiresAtUtc = CallRingWindow.ExpiresAtUtc(call);
        var data = new Dictionary<string, string>
        {
            ["type"] = "call.incoming",
            ["callId"] = call.CallId.ToString(),
            ["kind"] = call.Kind,
            ["conversationId"] = call.ConversationId?.ToString() ?? string.Empty,
            ["ringingAtUtc"] = Iso(call.RingingAtUtc),
            ["ringExpiresAtUtc"] = Iso(expiresAtUtc),
            ["tenantId"] = call.TenantId.ToString(),
            ["recipientUserId"] = call.CalleeUserId.ToString(),
        };
        return device.Platform == PushPlatform.ApnsVoip
            ? voipSender.SendAsync(new VoipPushMessage(device.Token, data, expiresAtUtc), ct)
            : pushSender.SendAsync(Android(device, data, CallRingWindow.Remaining(call, Now)), ct);
    }

    private static PushMessage Android(
        PushDeviceToken device,
        IReadOnlyDictionary<string, string> data,
        TimeSpan timeToLive
    ) =>
        new(
            device.Token,
            device.Platform,
            string.Empty,
            string.Empty,
            data,
            TimeToLive: timeToLive > TimeSpan.Zero ? timeToLive : TimeSpan.FromSeconds(1)
        )
        {
            DataOnly = true,
        };

    // Un fallo de red o un proveedor colgado cuenta como no disponible para ese dispositivo y no frena a los demás.
    private async Task<Result> SendAsync(
        PushDeviceToken device,
        Func<CancellationToken, Task<Result>> send,
        CancellationToken ct
    )
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(SendTimeout);
        Result result;
        try
        {
            result = await send(timeout.Token);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            result = Result.Failure(new Error(PushErrorCodes.Unavailable, ex.Message));
        }
        if (result.IsFailure)
            logger.LogWarning(
                "Call push to {Platform} device {DeviceId} failed: {Code}",
                device.Platform,
                device.Id,
                result.Error.Code
            );
        return result;
    }

    private async Task RevokeInvalidAsync(
        Guid tenantId,
        IReadOnlyList<PushDeviceToken> targets,
        IReadOnlyList<Result> results,
        CancellationToken ct
    )
    {
        var revoked = false;
        for (var i = 0; i < results.Count; i++)
        {
            if (results[i].IsSuccess || results[i].Error.Code != PushErrorCodes.TokenInvalid)
                continue;
            await devices.RevokeAsync(tenantId, targets[i].Id, ct);
            revoked = true;
        }
        if (revoked)
            await unitOfWork.SaveChangesAsync(ct);
    }

    private static void ThrowIfTransient(IEnumerable<Result> results)
    {
        if (results.FirstOrDefault(r => r.IsFailure && PushErrorCodes.IsTransient(r.Error.Code)) is { } failed)
            throw new InvalidOperationException(failed.Error.Code);
    }

    private static string Iso(DateTime utc) =>
        utc.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
}
