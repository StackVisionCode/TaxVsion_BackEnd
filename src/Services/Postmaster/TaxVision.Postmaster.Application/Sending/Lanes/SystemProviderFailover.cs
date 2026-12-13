using System.Runtime.ExceptionServices;
using Microsoft.Extensions.Logging;
using TaxVision.Postmaster.Application.Abstractions;
using TaxVision.Postmaster.Application.Providers;
using TaxVision.Postmaster.Application.RateLimit;
using TaxVision.Postmaster.Application.Sending.Commands.DispatchSentMessage;
using TaxVision.Postmaster.Application.Sending.Commands.RecordSendResult;
using TaxVision.Postmaster.Domain.Sending;

namespace TaxVision.Postmaster.Application.Sending.Lanes;

/// <summary>
/// CA-18 (D-100): envío por el proveedor del sistema con respaldo automático. Si el principal falla por algo
/// pasajero o de la cuenta y hay un segundo proveedor, el mismo correo (mismo Message-ID) sale por él dentro del
/// mismo intento: un solo envío por mensaje. Sin segundo proveedor se comporta como antes.
/// </summary>
internal static class SystemProviderFailover
{
    /// <param name="Result">Con qué terminó el envío.</param>
    /// <param name="Failover">El cambio al respaldo; null si no hubo.</param>
    public sealed record Outcome(SendResult Result, ProviderFailover? Failover);

    public sealed record Send(
        SentMessage Message,
        RenderedContent Content,
        IReadOnlyList<InlineAssetBytes> InlineAssets,
        IReadOnlyList<OutboundAttachmentBytes> Attachments
    );

    public static async Task<Outcome> SendAsync(
        Send send,
        ResolvedEmailProvider primary,
        IProviderResolver resolver,
        IEmailProviderRateLimiter rateLimiter,
        IEmailSender sender,
        ILogger logger,
        CancellationToken ct
    )
    {
        SendResult first;
        EmailProviderUnreachableException? unreachable = null;
        try
        {
            first = await SendViaAsync(send, primary, sender, ct);
        }
        catch (EmailProviderUnreachableException ex)
        {
            unreachable = ex;
            first = new SendResult(false, null, ex.Message, [], ProviderFailure: ProviderFailureKind.Transient);
        }

        if (first.Success || first.ProviderFailure is null)
            return new Outcome(first, null);

        var backup = await BackupWithQuotaAsync(send.Message, primary, resolver, rateLimiter, logger, ct);
        if (backup is null)
        {
            // Sin respaldo: igual que antes, incluido el error de conexión.
            if (unreachable is not null)
                ExceptionDispatchInfo.Throw(unreachable);
            return new Outcome(first, null);
        }

        logger.LogWarning(
            "System provider {Primary} failed ({Failure}) for SentMessage {SentMessageId}; sending through backup {Backup}.",
            primary.ProviderCode,
            first.ProviderFailure,
            send.Message.Id,
            backup.ProviderCode
        );
        var failover = new ProviderFailover(
            first.ErrorReason ?? $"{first.ProviderFailure} failure.",
            backup.ProviderCode,
            backup.FromAddress,
            DateTime.UtcNow
        );
        try
        {
            return new Outcome(await SendViaAsync(send, backup, sender, ct), failover);
        }
        catch (EmailProviderUnreachableException ex)
        {
            return new Outcome(DispatchSentMessageHandler.Failed(ex.Message), failover);
        }
    }

    private static Task<SendResult> SendViaAsync(
        Send send,
        ResolvedEmailProvider provider,
        IEmailSender sender,
        CancellationToken ct
    ) => sender.SendAsync(send.Message, send.Content, provider, send.InlineAssets, send.Attachments, ct);

    // El respaldo también respeta su cupo; sin cupo no se cambia y queda el fallo del principal.
    private static async Task<ResolvedEmailProvider?> BackupWithQuotaAsync(
        SentMessage message,
        ResolvedEmailProvider primary,
        IProviderResolver resolver,
        IEmailProviderRateLimiter rateLimiter,
        ILogger logger,
        CancellationToken ct
    )
    {
        var backup = await resolver.ResolveSystemBackupAsync(ct);
        if (
            backup is null
            || string.Equals(backup.ProviderCode, primary.ProviderCode, StringComparison.OrdinalIgnoreCase)
        )
            return null;

        var quota = SystemLaneSender.ResolveStreamQuota(message.Stream, backup);
        if (quota is null)
            return null;
        var decision = await rateLimiter.AcquireAsync(
            backup.ProviderCode,
            message.TenantId,
            message.Stream,
            quota.Value,
            ct
        );
        if (decision.Allowed)
            return backup;

        logger.LogWarning(
            "Backup provider {Backup} is over its quota; SentMessage {SentMessageId} keeps the primary failure.",
            backup.ProviderCode,
            message.Id
        );
        return null;
    }
}
