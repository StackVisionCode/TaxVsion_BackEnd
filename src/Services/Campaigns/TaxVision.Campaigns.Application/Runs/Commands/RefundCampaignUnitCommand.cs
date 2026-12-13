using Microsoft.Extensions.Logging;
using TaxVision.Campaigns.Application.Runs.Abstractions;
using Wolverine;
using Wolverine.Attributes;

namespace TaxVision.Campaigns.Application.Runs.Commands;

/// <summary>
/// PW-06 (D-39): devolver al saldo un mensaje de campaña ya cobrado que no se entregó. Va por cola durable con el M2M
/// del tenant. <paramref name="LostAtUtc"/> decide en el Wallet si se llegó a cobrar.
/// </summary>
public sealed record RefundCampaignUnitCommand(
    Guid TenantId,
    Guid RunId,
    Guid RecipientId,
    DateTime LostAtUtc,
    int Attempt = 1
);

public static class RefundCampaignUnitHandler
{
    /// <summary>Un día de reintentos cada 30 min: para entonces el run ya se liquidó o su reserva venció.</summary>
    public const int MaxAttempts = 48;

    public static readonly TimeSpan RetryDelay = TimeSpan.FromMinutes(30);

    // La llamada al Wallet va fuera de cualquier transacción. Un fallo de red sale: lo reintenta la cola durable.
    [NonTransactional]
    public static async Task Handle(
        RefundCampaignUnitCommand command,
        IWalletRefundClient wallet,
        IMessageBus bus,
        ILogger<RefundCampaignUnitCommand> logger,
        CancellationToken ct
    )
    {
        var outcome = await wallet.RefundUnitAsync(
            command.TenantId,
            WalletReferenceTypes.CampaignRun,
            command.RunId,
            command.RecipientId,
            command.LostAtUtc,
            ct
        );
        if (outcome != WalletRefundOutcome.NotSettledYet)
            return;

        if (command.Attempt >= MaxAttempts)
        {
            logger.LogWarning(
                "Unit {RecipientId} of run {RunId}: the wallet reservation never settled; refund not applied.",
                command.RecipientId,
                command.RunId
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
