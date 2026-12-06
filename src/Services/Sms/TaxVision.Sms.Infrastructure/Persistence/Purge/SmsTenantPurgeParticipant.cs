using BuildingBlocks.CustomerVisibility;
using BuildingBlocks.Messaging.TenantIntegrationEvents;
using Microsoft.EntityFrameworkCore;
using TaxVision.Sms.Domain.Customers;
using TaxVision.Sms.Domain.Messages;
using TaxVision.Sms.Domain.OptOut;
using TaxVision.Sms.Domain.Permissions;
using TaxVision.Sms.Domain.RateLimiting;
using TaxVision.Sms.Domain.Webhooks;

namespace TaxVision.Sms.Infrastructure.Persistence.Purge;

/// <summary>V2-F5-L11: borra los datos de una oficina en la base de Sms, salvo las bajas (registro legal).</summary>
public sealed class SmsTenantPurgeParticipant(SmsDbContext db) : ITenantPurgeParticipant
{
    public const string ServiceName = "Sms";

    public string Service => ServiceName;

    /// <summary>Lo que se borra, hijas primero.</summary>
    public static IReadOnlyList<Type> PurgedEntities { get; } =
    [
        typeof(SmsMedia),
        typeof(SmsMessage),
        typeof(ProcessedWebhook),
        typeof(CustomerAssignmentProjection),
        typeof(CustomerContactPolicyProjection),
        typeof(UserPermissionsProjection),
        typeof(RolePermissionsProjection),
        typeof(TenantPlanCodeProjection),
    ];

    /// <summary>Lo que se conserva, con su motivo.</summary>
    public static IReadOnlyDictionary<Type, string> RetainedEntities { get; } =
        new Dictionary<Type, string>
        {
            // Registro legal de bajas (TCPA), decisión del dueño.
            [typeof(SmsOptOut)] = TenantPurgeLegalExceptions.LegalRecords,
        };

    public async Task<TenantPurgeOutcome> PurgeAsync(Guid tenantId, CancellationToken ct)
    {
        long deleted = await db
            .SmsMedia.IgnoreQueryFilters()
            .Where(m => db.SmsMessages.IgnoreQueryFilters().Any(s => s.Id == m.SmsMessageId && s.TenantId == tenantId))
            .ExecuteDeleteAsync(ct);
        deleted += await ByTenant<SmsMessage>(tenantId, ct);
        deleted += await db
            .ProcessedWebhooks.IgnoreQueryFilters()
            .Where(w => w.TenantId == tenantId)
            .ExecuteDeleteAsync(ct);
        deleted += await ByTenant<CustomerAssignmentProjection>(tenantId, ct);
        deleted += await ByTenant<CustomerContactPolicyProjection>(tenantId, ct);
        deleted += await ByTenant<UserPermissionsProjection>(tenantId, ct);
        deleted += await ByTenant<RolePermissionsProjection>(tenantId, ct);
        deleted += await ByTenant<TenantPlanCodeProjection>(tenantId, ct);
        return new TenantPurgeOutcome(
            deleted,
            RetainedLegalExceptions: TenantPurgeLegalExceptions.CodesFor(ServiceName)
        );
    }

    private Task<int> ByTenant<T>(Guid tenantId, CancellationToken ct)
        where T : class =>
        db.Set<T>()
            .IgnoreQueryFilters()
            .Where(e => EF.Property<Guid>(e, "TenantId") == tenantId)
            .ExecuteDeleteAsync(ct);
}
