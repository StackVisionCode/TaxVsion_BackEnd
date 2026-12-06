using TaxVision.PaymentClient.Application.Abstractions;
using TaxVision.PaymentClient.Domain.Recurring;

namespace TaxVision.PaymentClient.Application.Recurring;

/// <summary>L2-01: cuando la oficina vuelve a poder cobrar (reactivada o con plan otra vez), los períodos que vencieron
/// mientras no podía se omiten y se cobra desde el siguiente. Sin atrasos y sin cancelar el recurrente.</summary>
internal static class OverduePeriodSkipper
{
    private const string SkipReason = "The tenant could not operate when this period was due.";

    // Tope de seguridad: las fechas siempre avanzan, así que el bucle termina antes.
    private const int MaxPeriodsToSkip = 5000;

    public static async Task SkipPeriodsDueAsync(
        ITenantRecurringPaymentRepository plans,
        Guid tenantId,
        DateTime nowUtc,
        CancellationToken ct
    )
    {
        foreach (var plan in await plans.GetActiveWithDuePendingSchedulesByTenantAsync(tenantId, nowUtc, ct))
        {
            for (var i = 0; i < MaxPeriodsToSkip; i++)
            {
                var due = plan
                    .Schedules.Where(s => s.Status == RecurringScheduleStatus.Pending && s.ScheduledDate <= nowUtc)
                    .ToList();
                if (due.Count == 0)
                    break;

                foreach (var schedule in due)
                    plan.SkipSchedule(schedule.Id, SkipReason, Guid.Empty, nowUtc);

                // Igual que tras un cobro: el siguiente se genera solo si no queda otro por delante.
                if (
                    plan.Schedules.Any(s =>
                        s.Status is RecurringScheduleStatus.Pending or RecurringScheduleStatus.RetryPending
                    )
                )
                    break;

                var generated = plan.GenerateSchedules(1, nowUtc);
                if (generated.IsFailure || generated.Value.Count == 0)
                    break;
            }
        }
    }
}
