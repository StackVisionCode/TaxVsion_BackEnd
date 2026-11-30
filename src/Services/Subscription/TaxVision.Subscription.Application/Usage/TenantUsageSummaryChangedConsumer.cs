using BuildingBlocks.Common;
using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Subscription.Domain.Usage;

namespace TaxVision.Subscription.Application.Usage;

/// <summary>
/// Proyecta el consumo que publica cada servicio dueño. Idempotente por <c>Sequence</c>: una lectura repetida o
/// atrasada no cambia nada. Llega por la cola <c>subscription-events</c>, ya enlazada al fanout de eventos.
/// </summary>
public static class TenantUsageSummaryChangedConsumer
{
    public static async Task Handle(
        TenantUsageSummaryChangedIntegrationEvent evt,
        ITenantUsageSummaryRepository repository,
        IUnitOfWork unitOfWork,
        ICorrelationContext correlation,
        CancellationToken ct
    )
    {
        using (correlation.Push(evt.CorrelationId))
        {
            var reading = ReadingOf(evt);
            // Una lectura mal formada no se reintenta: la siguiente trae el total.
            if (reading.IsFailure)
                return;

            if (await ApplyAsync(evt.TenantId, reading.Value, repository, ct))
                await unitOfWork.SaveChangesAsync(ct);
        }
    }

    private static async Task<bool> ApplyAsync(
        Guid tenantId,
        TenantUsageReading reading,
        ITenantUsageSummaryRepository repository,
        CancellationToken ct
    )
    {
        var existing = await repository.GetAsync(tenantId, reading.Key, reading.PeriodKey, ct);
        if (existing is not null)
            return existing.ApplyIfNewer(reading);

        var created = TenantUsageSummary.Create(tenantId, reading);
        if (created.IsFailure)
            return false;
        await repository.AddAsync(created.Value, ct);
        return true;
    }

    private static Result<TenantUsageReading> ReadingOf(TenantUsageSummaryChangedIntegrationEvent evt) =>
        TenantUsageReading.Create(
            evt.Key,
            evt.PeriodKey,
            evt.PeriodStartUtc,
            evt.PeriodEndUtc,
            evt.Used,
            evt.Reserved,
            evt.Sequence,
            evt.MeasuredAtUtc
        );
}
