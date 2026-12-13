using BuildingBlocks.Results;
using TaxVision.Postmaster.Application.Abstractions;
using TaxVision.Postmaster.Domain.Sending;

namespace TaxVision.Postmaster.Application.Sending.Commands.RecordSendResult;

/// <summary>
/// Resultado del proveedor, en su propia transacción (PMS-01).
/// </summary>
public sealed record RecordSendResultCommand(
    Guid SentMessageId,
    SendResult Result,
    string FallbackFailureReason,
    MailboxFallback? Fallback,
    ProviderFailover? Failover = null
);

/// <summary>CA-18 (D-100): falló el proveedor principal del sistema y el correo salió (o se intentó) por el de respaldo.</summary>
public sealed record ProviderFailover(
    string FailureReason,
    string BackupProviderCode,
    string BackupFromAddress,
    DateTime AtUtc
)
{
    public Result ApplyTo(SentMessage message) =>
        message.SwitchToBackupProvider(FailureReason, BackupProviderCode, BackupFromAddress, AtUtc);
}

/// <summary>El buzón falló y el correo salió (o se intentó) por el proveedor del sistema.</summary>
public sealed record MailboxFallback(
    string FailureReason,
    string SystemProviderCode,
    string SystemFromAddress,
    string? FromDisplayName,
    string ReplyTo,
    DateTime AtUtc,
    string? DecisionReason = null
)
{
    public Result ApplyTo(SentMessage message) =>
        message.FallBackToSystemProvider(
            FailureReason,
            SystemProviderCode,
            SystemFromAddress,
            FromDisplayName,
            ReplyTo,
            AtUtc,
            DecisionReason
        );
}
