using BuildingBlocks.Common;
using BuildingBlocks.Messaging.WalletIntegrationEvents;
using BuildingBlocks.Persistence;
using Microsoft.Extensions.Logging;
using TaxVision.Campaigns.Application.Scheduling.Abstractions;
using TaxVision.Campaigns.Domain.Scheduling;

namespace TaxVision.Campaigns.Application.Scheduling.Consumers;

/// <summary>
/// PW-06 (D-39): entró dinero al Wallet de la oficina; las campañas pausadas por falta de saldo hace 7 días o menos
/// salen solas. Si el saldo todavía no alcanza, el disparo las vuelve a pausar y avisa.
/// </summary>
public static class ResumeSchedulesOnTopUpConsumer
{
    // Solo lo que suma dinero nuevo: apartar, liberar o cobrar un envío no reanuda nada.
    private static readonly HashSet<string> FundingReasons = ["topup", "reward", "adjust"];

    public static async Task Handle(
        WalletBalanceChangedIntegrationEvent evt,
        ICampaignScheduleRepository schedules,
        IUnitOfWork unitOfWork,
        ICorrelationContext correlation,
        ILogger<CampaignSchedule> logger,
        CancellationToken ct
    )
    {
        using (
            correlation.Push(
                string.IsNullOrWhiteSpace(evt.CorrelationId) ? evt.EventId.ToString("N") : evt.CorrelationId
            )
        )
        {
            if (evt.Reason is null || !FundingReasons.Contains(evt.Reason))
                return;

            var nowUtc = DateTime.UtcNow;
            var since = nowUtc - CampaignSchedule.FundsResumeWindow;
            var paused = await schedules.ListPausedForFundsAsync(evt.TenantId, since, ct);
            var resumed = paused.Count(schedule => schedule.ResumeAfterTopUp(nowUtc).IsSuccess);
            if (resumed == 0)
                return;

            await unitOfWork.SaveChangesAsync(ct);
            logger.LogInformation(
                "Tenant {TenantId} added funds: {Count} paused campaign schedule(s) resumed.",
                evt.TenantId,
                resumed
            );
        }
    }
}
