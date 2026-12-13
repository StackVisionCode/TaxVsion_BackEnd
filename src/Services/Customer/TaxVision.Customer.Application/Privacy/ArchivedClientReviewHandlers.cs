using BuildingBlocks.Messaging.CustomerIntegrationEvents;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using TaxVision.Customer.Application.Abstractions;
using TaxVision.Customer.Domain.Privacy;

namespace TaxVision.Customer.Application.Privacy;

/// <summary>PB-14: lista de clientes archivados sin actividad de la oficina, para el enlace del aviso.</summary>
public sealed record ListStaleArchivedClientsQuery(Guid TenantId);

public sealed record StaleArchivedClientsResponse(
    int InactiveYears,
    DateTime CutoffUtc,
    int TotalCount,
    IReadOnlyList<StaleArchivedClient> Items
);

public static class ListStaleArchivedClientsHandler
{
    public const int MaxItems = 500;

    public static async Task<StaleArchivedClientsResponse> Handle(
        ListStaleArchivedClientsQuery query,
        IArchivedClientReviewStore store,
        IPrivacyRequestRepository privacy,
        TimeProvider time,
        CancellationToken ct
    )
    {
        var years = (await privacy.GetSettingsAsync(ct)).ArchivedClientReviewYears;
        var cutoff = ArchivedClientReview.CutoffFor(time.GetUtcNow().UtcDateTime, years);
        var total = await store.CountStaleArchivedAsync(query.TenantId, cutoff, ct);
        var items = await store.ListStaleArchivedAsync(query.TenantId, cutoff, MaxItems, ct);
        return new StaleArchivedClientsResponse(years, cutoff, total, items);
    }
}

/// <summary>
/// PB-14 (D-95): una vez al mes, por oficina, cuenta los clientes archivados sin actividad y avisa a los
/// administradores. No borra nada: el administrador decide con "Delete client". Una unidad por oficina (con outbox).
/// </summary>
public static class ArchivedClientReviewSweep
{
    public static async Task<int> RunAsync(
        IServiceProvider services,
        ITransactionalUnitRunner runner,
        DateTime nowUtc,
        ILogger logger,
        CancellationToken ct
    )
    {
        int years;
        IReadOnlyList<Guid> tenants;
        using (var scope = services.CreateScope())
        {
            years = (
                await scope.ServiceProvider.GetRequiredService<IPrivacyRequestRepository>().GetSettingsAsync(ct)
            ).ArchivedClientReviewYears;
            tenants = await scope
                .ServiceProvider.GetRequiredService<IArchivedClientReviewStore>()
                .ListTenantsWithStaleArchivedAsync(ArchivedClientReview.CutoffFor(nowUtc, years), ct);
        }

        var notified = 0;
        foreach (var tenantId in tenants)
        {
            try
            {
                await runner.RunAsync(
                    async (unit, token) =>
                    {
                        var recorded = await RecordForTenantAsync(
                            tenantId,
                            years,
                            nowUtc,
                            unit.Services.GetRequiredService<IArchivedClientReviewStore>(),
                            unit.PublishAsync,
                            token
                        );
                        if (recorded)
                            notified++;
                        return recorded;
                    },
                    ct
                );
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                // Una oficina que falla no frena a las demás; el próximo pase la reintenta.
                logger.LogWarning(ex, "Archived client review failed for tenant {TenantId}.", tenantId);
            }
        }
        return notified;
    }

    /// <summary>Deja la constancia del mes y publica el aviso. Falso si ya se avisó este mes o no hay clientes.</summary>
    public static async Task<bool> RecordForTenantAsync(
        Guid tenantId,
        int inactiveYears,
        DateTime nowUtc,
        IArchivedClientReviewStore store,
        Func<object, ValueTask> publish,
        CancellationToken ct
    )
    {
        if (await store.WasReviewedAsync(tenantId, ArchivedClientReview.PeriodOf(nowUtc), ct))
            return false;

        var cutoff = ArchivedClientReview.CutoffFor(nowUtc, inactiveYears);
        var count = await store.CountStaleArchivedAsync(tenantId, cutoff, ct);
        var review = ArchivedClientReview.Record(tenantId, nowUtc, inactiveYears, count);
        if (review.IsFailure)
            return false;

        await store.AddAsync(review.Value, ct);
        await publish(
            new ArchivedClientsReviewDueIntegrationEvent
            {
                TenantId = tenantId,
                ReviewId = review.Value.Id,
                Period = review.Value.Period,
                StaleCount = review.Value.StaleCount,
                InactiveYears = review.Value.InactiveYears,
                CutoffUtc = review.Value.CutoffUtc,
                CorrelationId = review.Value.Id.ToString(),
            }
        );
        return true;
    }
}
