using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using Microsoft.Extensions.Logging;
using TaxVision.Notification.Application.Abstractions;
using TaxVision.Notification.Domain.Notifications;
using TaxVision.Notification.Domain.Preferences;

namespace TaxVision.Notification.Application.Common;

public sealed record PushDispatchRequest(
    Guid TenantId,
    Guid RecipientUserId,
    string Title,
    string Body,
    NotificationCategory Category,
    string Kind,
    string TemplateKey,
    Guid? RelatedEventId,
    string? CorrelationId,
    IReadOnlyDictionary<string, string>? Data = null,
    string? Topic = null,
    string? Tag = null,
    string? Link = null,
    bool SkipWhenNoDevices = false,
    // Reintento dirigido: solo estos dispositivos (los que fallaron de forma transitoria).
    IReadOnlyList<Guid>? DeviceIds = null,
    // Vida del aviso en FCM. Null = lo de siempre.
    TimeSpan? TimeToLive = null,
    // Solo estas plataformas (p. ej. llamada entrante solo a móvil). Null = todas.
    IReadOnlySet<PushPlatform>? Platforms = null,
    // Alta por defecto (lo de siempre); las campañas van en Normal.
    PushPriority Priority = PushPriority.High,
    // CMP-030: solo dispositivos con actividad en este plazo. Null = todos los activos (lo de siempre).
    TimeSpan? DeviceMaxIdle = null,
    // Solo plataformas cuya aplicación tiene acceso comercial en la oficina (campañas).
    bool RequireAppAccess = false
);

/// <param name="Error">Null si salió por al menos un dispositivo o no correspondía enviar.</param>
/// <param name="RetryableDeviceIds">Dispositivos con fallo transitorio: se reintenta solo a esos.</param>
/// <param name="FailureCodes">Un código por dispositivo fallido, para métricas.</param>
/// <param name="Suppressed">Por qué no se envió aunque no haya error (usuario inactivo o preferencia apagada).</param>
/// <param name="DevicesAttempted">Dispositivos a los que se intentó enviar.</param>
/// <param name="DevicesAccepted">Dispositivos que el proveedor aceptó.</param>
public sealed record PushDispatchOutcome(
    Error? Error,
    IReadOnlyList<Guid> RetryableDeviceIds,
    IReadOnlyList<string> FailureCodes,
    DeliveryGateDecision? Suppressed = null,
    int DevicesAttempted = 0,
    int DevicesAccepted = 0
)
{
    public static PushDispatchOutcome Done { get; } = new(null, [], []);
}

/// <summary>Canal push: fan-out por dispositivo, un log por envío y reintento dirigido.</summary>
public sealed class PushDispatch(
    IPushSender pushSender,
    IPushDeviceTokenRepository pushDeviceTokens,
    INotificationLogRepository logs,
    DispatchChannelGate gate,
    IUnitOfWork unitOfWork,
    INotificationDispatchMetrics metrics,
    IPushAttemptRecorder pushAttempts,
    TimeProvider clock,
    ITenantAppAccess appAccess,
    ILogger<PushDispatch> logger
)
{
    public const string NoDeviceReason = "no_device";

    // Más que lo que tarda un envío a todos los dispositivos; pasado esto, el Pending es un intento muerto.
    private static readonly TimeSpan PendingInFlight = TimeSpan.FromMinutes(2);

    private static readonly Error NoDevices = new(
        "Notification.NoPushDevices",
        "Recipient has no registered push devices."
    );

    /// <summary>
    /// Envía a TODOS los dispositivos activos del usuario (fan-out best-effort:
    /// un solo dispositivo entregado ya cuenta como Sent — mismo criterio que
    /// el multicast nativo de FCM/APNs, para no perder el aviso por un
    /// dispositivo viejo/desinstalado). Falla con `Notification.NoPushDevices`
    /// si el usuario no tiene ningún token registrado (sin escribir log).
    /// </summary>
    public async Task<Result> SendAsync(PushDispatchRequest request, CancellationToken ct = default)
    {
        var outcome = await DispatchAsync(request, ct);
        return outcome.Error is null ? Result.Success() : Result.Failure(outcome.Error);
    }

    /// <summary>
    /// Igual que <see cref="SendAsync"/>, pero informa qué dispositivos fallaron de forma transitoria para
    /// reintentar solo esos. Un error del proveedor no lanza. Con <see cref="PushDispatchRequest.DeviceIds"/>
    /// envía solo a esos dispositivos, cada uno con su log: el log del evento puede estar Sent por otro
    /// dispositivo y no debe frenar el reintento.
    /// </summary>
    public async Task<PushDispatchOutcome> DispatchAsync(PushDispatchRequest request, CancellationToken ct = default)
    {
        var decision = await gate.DecideAsync(
            request.TenantId,
            request.RecipientUserId,
            request.RecipientUserId,
            request.Category,
            NotificationChannel.Push,
            request.Kind,
            ct
        );
        if (decision != DeliveryGateDecision.Allowed)
            return PushDispatchOutcome.Done with { Suppressed = decision };

        var devices = await EligibleDevicesAsync(request, ct);
        if (request.DeviceIds is { Count: > 0 } targets)
            return await RetryDevicesAsync(request, devices.Where(device => targets.Contains(device.Id)), ct);
        if (devices.Count == 0 && request.SkipWhenNoDevices)
        {
            metrics.RecordNoRecipient(request.Kind, "Push");
            return PushDispatchOutcome.Done;
        }
        return await SendToDevicesAsync(
            request,
            devices,
            NotificationRecipient.ForPushTarget(request.RecipientUserId),
            ct
        );
    }

    /// <summary>
    /// Gate y dispositivos sin llamar a FCM: el envío lo hace la cola de push (N8-04), que repite estos pasos.
    /// </summary>
    public async Task<PushDispatchOutcome> EnqueueAsync(
        PushDispatchRequest request,
        IPushDeliveryQueue queue,
        CancellationToken ct = default
    )
    {
        if (!await AllowsAsync(request.TenantId, request.RecipientUserId, request.Category, request.Kind, ct))
            return PushDispatchOutcome.Done;
        var devices = await pushDeviceTokens.ListActiveForUserAsync(request.TenantId, request.RecipientUserId, ct);
        if (!devices.Any(device => request.Platforms?.Contains(device.Platform) ?? true))
        {
            metrics.RecordNoRecipient(request.Kind, "Push");
            return request.SkipWhenNoDevices ? PushDispatchOutcome.Done : new(NoDevices, [], []);
        }
        await queue.EnqueueAsync(new DeliverPush(request.TenantId, request), ct);
        return PushDispatchOutcome.Done;
    }

    /// <summary>
    /// Preferencia y dispositivos, sin escribir log: permite omitir el render del push cuando no saldría.
    /// <see cref="SendAsync"/> repite estos gates al enviar.
    /// </summary>
    public async Task<bool> CanSendAsync(
        Guid tenantId,
        Guid recipientUserId,
        NotificationCategory category,
        string kind,
        CancellationToken ct = default
    )
    {
        if (!await AllowsAsync(tenantId, recipientUserId, category, kind, ct))
            return false;
        var devices = await pushDeviceTokens.ListActiveForUserAsync(tenantId, recipientUserId, ct);
        if (devices.Count > 0)
            return true;
        metrics.RecordNoRecipient(kind, "Push");
        return false;
    }

    // Activos del usuario, por plataforma pedida y, en campañas, frescos y de una aplicación con acceso.
    private async Task<IReadOnlyList<PushDeviceToken>> EligibleDevicesAsync(
        PushDispatchRequest request,
        CancellationToken ct
    )
    {
        var devices = await pushDeviceTokens.ListActiveForUserAsync(request.TenantId, request.RecipientUserId, ct);
        if (request.Platforms is { } platforms)
            devices = devices.Where(device => platforms.Contains(device.Platform)).ToList();
        if (request.DeviceMaxIdle is { } maxIdle)
        {
            var now = clock.GetUtcNow().UtcDateTime;
            devices = devices.Where(device => device.IsFreshAt(now, maxIdle)).ToList();
        }
        return request.RequireAppAccess ? await WithAppAccessAsync(request.TenantId, devices, ct) : devices;
    }

    private async Task<IReadOnlyList<PushDeviceToken>> WithAppAccessAsync(
        Guid tenantId,
        IReadOnlyList<PushDeviceToken> devices,
        CancellationToken ct
    )
    {
        var allowed = new List<PushDeviceToken>(devices.Count);
        var byKey = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach (var device in devices)
        {
            var key = PushPlatformAccess.KeyFor(device.Platform);
            if (!byKey.TryGetValue(key, out var hasAccess))
                byKey[key] = hasAccess = await appAccess.HasAccessAsync(tenantId, key, ct);
            if (hasAccess)
                allowed.Add(device);
        }
        return allowed;
    }

    private Task<bool> AllowsAsync(
        Guid tenantId,
        Guid recipientUserId,
        NotificationCategory category,
        string kind,
        CancellationToken ct
    ) => gate.AllowsAsync(tenantId, recipientUserId, recipientUserId, category, NotificationChannel.Push, kind, ct);

    // Un dispositivo revocado o dado de baja entre intentos simplemente ya no está en la lista.
    private async Task<PushDispatchOutcome> RetryDevicesAsync(
        PushDispatchRequest request,
        IEnumerable<PushDeviceToken> devices,
        CancellationToken ct
    )
    {
        var retryable = new List<Guid>();
        var codes = new List<string>();
        Error? error = null;
        int attempted = 0,
            accepted = 0;
        foreach (var device in devices)
        {
            var recipient = NotificationRecipient.ForDevice(request.RecipientUserId, device.Id);
            var outcome = await SendToDevicesAsync(request, [device], recipient, ct);
            retryable.AddRange(outcome.RetryableDeviceIds);
            codes.AddRange(outcome.FailureCodes);
            error ??= outcome.Error;
            attempted += outcome.DevicesAttempted;
            accepted += outcome.DevicesAccepted;
        }
        return new(error, retryable, codes, DevicesAttempted: attempted, DevicesAccepted: accepted);
    }

    private async Task<PushDispatchOutcome> SendToDevicesAsync(
        PushDispatchRequest request,
        IReadOnlyList<PushDeviceToken> devices,
        NotificationRecipient recipient,
        CancellationToken ct
    )
    {
        // Sin dispositivo no hay entrega posible ni fila de auditoría. El error sigue saliendo para Campaigns.
        if (devices.Count == 0)
        {
            metrics.RecordNoRecipient(request.Kind, "Push");
            return new(NoDevices, [], []);
        }

        if (request.RelatedEventId is { } eventId && await WasSentAsync(request, eventId, recipient, ct))
            return PushDispatchOutcome.Done;

        var logResult = NotificationLog.Create(
            request.TenantId,
            NotificationChannel.Push,
            recipient,
            request.Title,
            request.TemplateKey,
            request.RelatedEventId,
            request.CorrelationId,
            request.Kind
        );
        if (logResult.IsFailure)
        {
            logger.LogError(
                "Invalid notification log for template {TemplateKey}: {Error}",
                request.TemplateKey,
                logResult.Error.Message
            );
            return new(logResult.Error, [], []);
        }

        var log = logResult.Value;
        await pushAttempts.RecordAttemptAsync(log, ct);

        var anySucceeded = false;
        var failures = new List<(Guid DeviceId, Error Error)>();
        foreach (var device in devices)
        {
            var sendResult = await SendToDeviceAsync(request, device, ct);
            if (sendResult.IsSuccess)
            {
                anySucceeded = true;
                continue;
            }
            failures.Add((device.Id, sendResult.Error));
            logger.LogWarning(
                "Push to device {DeviceId} for user {UserId} failed: {Error}",
                device.Id,
                request.RecipientUserId,
                sendResult.Error.Message
            );

            // Fase 7 — el proveedor (FcmPushSender) confirma que el token ya no es
            // entregable (app desinstalada/token expirado). Se revoca acá, no en el sender,
            // porque solo el dispatcher tiene el device.Id resuelto de la proyección local.
            if (sendResult.Error.Code == PushErrorCodes.TokenInvalid)
                await pushDeviceTokens.RevokeAsync(request.TenantId, device.Id, ct);
        }

        var retryable = failures
            .Where(failure => PushErrorCodes.IsTransient(failure.Error.Code))
            .Select(failure => failure.DeviceId)
            .ToList();
        var codes = failures.Select(failure => failure.Error.Code).ToList();
        if (anySucceeded)
        {
            await pushAttempts.RecordSentAsync(request.TenantId, log.Id, CancellationToken.None);
            metrics.RecordSent(request.Kind, "Push");
            await unitOfWork.SaveChangesAsync(ct);
            return new(
                null,
                retryable,
                codes,
                DevicesAttempted: devices.Count,
                DevicesAccepted: devices.Count - failures.Count
            );
        }

        // Si algún dispositivo falló de forma transitoria, su código manda: el envío se puede reintentar.
        var failed =
            failures.FirstOrDefault(failure => PushErrorCodes.IsTransient(failure.Error.Code)).Error
            ?? failures[^1].Error;
        await pushAttempts.RecordFailedAsync(request.TenantId, log.Id, failed.Message, CancellationToken.None);
        metrics.RecordFailed(request.Kind, "Push");
        await unitOfWork.SaveChangesAsync(ct);
        return new(failed, retryable, codes, DevicesAttempted: devices.Count);
    }

    // Una excepción del proveedor (red, timeout) cuenta como no disponible para ese dispositivo.
    private async Task<Result> SendToDeviceAsync(
        PushDispatchRequest request,
        PushDeviceToken device,
        CancellationToken ct
    )
    {
        try
        {
            return await pushSender.SendAsync(
                new PushMessage(
                    device.Token,
                    device.Platform,
                    request.Title,
                    request.Body,
                    request.Data,
                    request.Topic,
                    request.Tag,
                    request.Link,
                    request.TimeToLive
                )
                {
                    Priority = request.Priority,
                },
                ct
            );
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return Result.Failure(new Error(PushErrorCodes.Unavailable, ex.Message));
        }
    }

    private async Task<bool> WasSentAsync(
        PushDispatchRequest request,
        Guid eventId,
        NotificationRecipient recipient,
        CancellationToken ct
    )
    {
        var existing = await logs.GetByRelatedEventAsync(
            request.TenantId,
            eventId,
            request.Kind,
            NotificationChannel.Push,
            recipient.Value,
            ct
        );
        // Failed no frena el reintento. Un Pending reciente es un envío en curso o recién cortado: pudo salir.
        return existing?.Status switch
        {
            NotificationStatus.Sent or NotificationStatus.Delivered => true,
            NotificationStatus.Pending => clock.GetUtcNow().UtcDateTime - existing.CreatedAtUtc < PendingInFlight,
            _ => false,
        };
    }
}
