using Microsoft.Extensions.Logging;
using TaxVision.Sms.Application.Messages.Abstractions;
using Wolverine;
using Wolverine.Attributes;

namespace TaxVision.Sms.Application.Messages.Commands;

/// <summary>
/// PW-18 (D-39): devolver al saldo un SMS que el proveedor aceptó y después no entregó. Va por cola durable con el M2M
/// del tenant. <paramref name="LostAtUtc"/> decide en el Wallet si se llegó a cobrar.
/// </summary>
public sealed record RefundUndeliveredSmsCommand(
    Guid TenantId,
    Guid BatchId,
    Guid MessageId,
    DateTime LostAtUtc,
    int Attempt = 1
);

public static class RefundUndeliveredSmsHandler
{
    /// <summary>Un día de reintentos cada 30 min: para entonces la reserva del lote ya se liquidó o venció.</summary>
    public const int MaxAttempts = 48;

    public static readonly TimeSpan RetryDelay = TimeSpan.FromMinutes(30);

    // La llamada al Wallet va fuera de cualquier transacción. Un fallo de red sale: lo reintenta la cola durable.
    [NonTransactional]
    public static async Task Handle(
        RefundUndeliveredSmsCommand command,
        IWalletRefundClient wallet,
        IMessageBus bus,
        ILogger<RefundUndeliveredSmsCommand> logger,
        CancellationToken ct
    )
    {
        var outcome = await wallet.RefundUnitAsync(
            command.TenantId,
            WalletReferenceTypes.IndividualSms,
            command.BatchId,
            command.MessageId,
            command.LostAtUtc,
            ct
        );
        if (outcome != WalletRefundOutcome.NotSettledYet)
            return;

        if (command.Attempt >= MaxAttempts)
        {
            logger.LogWarning(
                "SMS {MessageId} of batch {BatchId}: the wallet batch never settled; refund not applied.",
                command.MessageId,
                command.BatchId
            );
            return;
        }

        await bus.PublishAsync(
            command with
            {
                Attempt = command.Attempt + 1,
            },
            new DeliveryOptions { ScheduleDelay = RetryDelay }
        );
    }
}
