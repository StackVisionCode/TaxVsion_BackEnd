using BuildingBlocks.Messaging.TenantIntegrationEvents;
using BuildingBlocks.Security;
using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using TaxVision.PaymentClient.Application.Abstractions.Payments;
using TaxVision.PaymentClient.Application.TenantPaymentConfigs.Common;
using TaxVision.PaymentClient.Domain.Audit;
using TaxVision.PaymentClient.Domain.Connect;
using TaxVision.PaymentClient.Domain.Payables;
using TaxVision.PaymentClient.Domain.PaymentLinks;
using TaxVision.PaymentClient.Domain.Payouts;
using TaxVision.PaymentClient.Domain.Permissions;
using TaxVision.PaymentClient.Domain.RateLimiting;
using TaxVision.PaymentClient.Domain.Recurring;
using TaxVision.PaymentClient.Domain.TenantPaymentConfigs;
using TaxVision.PaymentClient.Domain.TenantPayments;
using TaxVision.PaymentClient.Domain.Tenants;
using TaxVision.PaymentClient.Domain.Webhooks;
using TaxVision.PaymentClient.Infrastructure.Persistence;

namespace TaxVision.PaymentClient.Infrastructure.Purge;

/// <summary>
/// V2-F5-L11: borra en la base de PaymentClient todo lo de una oficina purgada, hijas primero. Los métodos de pago
/// tokenizados (referencias de los recurrentes) y la configuración del proveedor se borran en local; antes se quitan
/// del proveedor los webhooks que registró TaxOffix (CP-06). Conserva la auditoría de pagos de la oficina (decisión del
/// dueño).
/// </summary>
public sealed class PaymentClientTenantPurgeParticipant(
    PaymentClientDbContext db,
    IPaymentAdapterFactory adapters,
    ISecretProtector secretProtector,
    ILogger<PaymentClientTenantPurgeParticipant> logger
) : ITenantPurgeParticipant
{
    public const string ServiceName = "PaymentClient";

    public string Service => ServiceName;

    /// <summary>Tablas que se borran, en el orden del borrado.</summary>
    public static IReadOnlyList<Type> PurgedEntities { get; } =
    [
        typeof(RefundLine),
        typeof(TenantPaymentAttempt),
        typeof(RecurringPaymentExecution),
        typeof(RecurringSchedule),
        typeof(TenantPayment),
        typeof(TenantRecurringPayment),
        typeof(PayoutScheduleItem),
        typeof(PayoutSchedule),
        typeof(TenantWebhookEndpoint),
        typeof(TenantPaymentConfig),
        typeof(TenantConnectAccount),
        typeof(PaymentLink),
        typeof(PayableReference),
        typeof(WebhookEvent),
        typeof(UserPermissionsProjection),
        typeof(RolePermissionsProjection),
        typeof(TenantPlanCodeProjection),
        typeof(Tenant),
    ];

    /// <summary>Lo que se conserva, con su motivo.</summary>
    public static IReadOnlyDictionary<Type, string> RetainedEntities { get; } =
        new Dictionary<Type, string>
        {
            // Auditoría de la oficina, decisión del dueño.
            [typeof(PaymentAuditEntry)] = TenantPurgeLegalExceptions.OfficeAuditRecords,
        };

    public async Task<TenantPurgeOutcome> PurgeAsync(Guid tenantId, CancellationToken ct)
    {
        if (tenantId == PlatformTenant.Id)
            return new TenantPurgeOutcome(0);

        await DeleteProviderWebhooksAsync(tenantId, ct);

        long deleted = 0;
        deleted += await db.Set<RefundLine>().Where(e => e.TenantId == tenantId).ExecuteDeleteAsync(ct);
        deleted += await db.Set<TenantPaymentAttempt>().Where(e => e.TenantId == tenantId).ExecuteDeleteAsync(ct);
        deleted += await db.Set<RecurringPaymentExecution>().Where(e => e.TenantId == tenantId).ExecuteDeleteAsync(ct);
        deleted += await db.Set<RecurringSchedule>().Where(e => e.TenantId == tenantId).ExecuteDeleteAsync(ct);
        deleted += await Delete<TenantPayment>(tenantId, ct);
        deleted += await Delete<TenantRecurringPayment>(tenantId, ct);
        deleted += await db.Set<PayoutScheduleItem>().Where(e => e.TenantId == tenantId).ExecuteDeleteAsync(ct);
        deleted += await Delete<PayoutSchedule>(tenantId, ct);
        deleted += await db.Set<TenantWebhookEndpoint>().Where(e => e.TenantId == tenantId).ExecuteDeleteAsync(ct);
        deleted += await Delete<TenantPaymentConfig>(tenantId, ct);
        deleted += await Delete<TenantConnectAccount>(tenantId, ct);
        deleted += await Delete<PaymentLink>(tenantId, ct);
        deleted += await Delete<PayableReference>(tenantId, ct);
        deleted += await Delete<WebhookEvent>(tenantId, ct);
        deleted += await Delete<UserPermissionsProjection>(tenantId, ct);
        deleted += await Delete<RolePermissionsProjection>(tenantId, ct);
        deleted += await Delete<TenantPlanCodeProjection>(tenantId, ct);
        // Proyección de la oficina: su clave es el id de la oficina.
        deleted += await db.Tenants.Where(t => t.Id == tenantId).ExecuteDeleteAsync(ct);
        return new TenantPurgeOutcome(
            deleted,
            RetainedLegalExceptions: TenantPurgeLegalExceptions.CodesFor(ServiceName)
        );
    }

    // CP-06: mejor esfuerzo (la oficina pudo revocar su clave); el webhook huérfano ya no encuentra configuración.
    private async Task DeleteProviderWebhooksAsync(Guid tenantId, CancellationToken ct)
    {
        // IgnoreQueryFilters: purga, la oficina va en el predicado
        var configs = await db.Set<TenantPaymentConfig>()
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(c => c.TenantId == tenantId && c.ProviderWebhookId != null)
            .ToListAsync(ct);
        foreach (var config in configs)
            await PaymentWebhookAutoSetup.DeleteBestEffortAsync(
                config,
                config.ProviderWebhookId!,
                adapters,
                secretProtector,
                logger,
                ct
            );
    }

    private Task<int> Delete<T>(Guid tenantId, CancellationToken ct)
        where T : BuildingBlocks.Domain.TenantEntity =>
        db.Set<T>().IgnoreQueryFilters().Where(e => e.TenantId == tenantId).ExecuteDeleteAsync(ct);
}
