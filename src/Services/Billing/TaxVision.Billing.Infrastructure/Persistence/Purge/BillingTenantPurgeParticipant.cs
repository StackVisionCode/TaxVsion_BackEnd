using BuildingBlocks.CustomerVisibility;
using BuildingBlocks.Messaging.TenantIntegrationEvents;
using BuildingBlocks.TenantTimeZones;
using Microsoft.EntityFrameworkCore;
using TaxVision.Billing.Domain.Invoices;
using TaxVision.Billing.Domain.Numbering;
using TaxVision.Billing.Domain.Payments;
using TaxVision.Billing.Domain.Permissions;
using TaxVision.Billing.Domain.RateLimiting;
using TaxVision.Billing.Domain.Settings;
using TaxVision.Billing.Infrastructure.Persistence.Archive;

namespace TaxVision.Billing.Infrastructure.Persistence.Purge;

/// <summary>
/// V2-F5-L11: borra los datos de una oficina en la base de Billing, salvo las facturas de alta archivadas que TaxOffix
/// emitió a la oficina (excepción legal <c>taxoffix_invoices</c>, pendiente de confirmar por el dueño). Los PDF de
/// factura se borran como referencia; el binario lo purga CloudStorage.
/// </summary>
public sealed class BillingTenantPurgeParticipant(BillingDbContext db) : ITenantPurgeParticipant
{
    public const string ServiceName = "Billing";

    public string Service => ServiceName;

    /// <summary>Lo que se borra, hijas primero (las líneas de factura van con la factura).</summary>
    public static IReadOnlyList<Type> PurgedEntities { get; } =
    [
        typeof(InvoicePaymentLink),
        typeof(InvoiceStatusChange),
        typeof(InvoicePayment),
        typeof(Invoice),
        typeof(UnappliedPayment),
        typeof(IssuerProfile),
        typeof(InvoiceNumberSequence),
        typeof(TenantBillingSettings),
        typeof(CustomerAssignmentProjection),
        typeof(TenantTimeZoneProjection),
        typeof(AuthzUserPermissionsProjection),
        typeof(AuthzRolePermissionsProjection),
        typeof(TenantPlanCodeProjection),
    ];

    /// <summary>Lo que se conserva, con su motivo.</summary>
    public static IReadOnlyDictionary<Type, string> RetainedEntities { get; } =
        new Dictionary<Type, string>
        {
            // Excepción legal taxoffix_invoices (facturas de alta, serie ONB); falta que el dueño la confirme.
            [typeof(ArchivedPlatformInvoice)] = TenantPurgeLegalExceptions.TaxOffixInvoices,
        };

    public async Task<TenantPurgeOutcome> PurgeAsync(Guid tenantId, CancellationToken ct)
    {
        var invoices = db.Invoices.IgnoreQueryFilters().Where(i => i.TenantId == tenantId);

        long deleted = await db
            .InvoicePaymentLinks.IgnoreQueryFilters()
            .Where(l => invoices.Any(i => i.Id == l.InvoiceId))
            .ExecuteDeleteAsync(ct);
        deleted += await db.Set<InvoiceStatusChange>()
            .IgnoreQueryFilters()
            .Where(s => invoices.Any(i => i.Id == s.InvoiceId))
            .ExecuteDeleteAsync(ct);
        deleted += await db.Set<InvoicePayment>()
            .IgnoreQueryFilters()
            .Where(p => p.TenantId == tenantId || invoices.Any(i => i.Id == p.InvoiceId))
            .ExecuteDeleteAsync(ct);
        deleted += await DeleteInvoiceLinesAsync(tenantId, ct);
        deleted += await invoices.ExecuteDeleteAsync(ct);
        deleted += await ByTenant<UnappliedPayment>(tenantId, ct);
        deleted += await ByTenant<IssuerProfile>(tenantId, ct);
        deleted += await ByTenant<InvoiceNumberSequence>(tenantId, ct);
        deleted += await ByTenant<TenantBillingSettings>(tenantId, ct);
        deleted += await ByTenant<CustomerAssignmentProjection>(tenantId, ct);
        deleted += await ByTenant<TenantTimeZoneProjection>(tenantId, ct);
        deleted += await ByTenant<AuthzUserPermissionsProjection>(tenantId, ct);
        deleted += await ByTenant<AuthzRolePermissionsProjection>(tenantId, ct);
        deleted += await ByTenant<TenantPlanCodeProjection>(tenantId, ct);

        return new TenantPurgeOutcome(
            deleted,
            RetainedLegalExceptions: TenantPurgeLegalExceptions.CodesFor(ServiceName)
        );
    }

    // Las líneas son tipo propio (owned) en su tabla: EF no las borra con ExecuteDelete; se cuentan aquí.
    private Task<int> DeleteInvoiceLinesAsync(Guid tenantId, CancellationToken ct)
    {
        var invoice = db.Model.FindEntityType(typeof(Invoice))!;
        var lines = invoice.FindNavigation(nameof(Invoice.Lines))!.TargetEntityType;
        var sql =
            $"DELETE l FROM [{lines.GetSchema()}].[{lines.GetTableName()}] l "
            + $"WHERE EXISTS (SELECT 1 FROM [{invoice.GetSchema()}].[{invoice.GetTableName()}] i "
            + "WHERE i.[Id] = l.[InvoiceId] AND i.[TenantId] = {0})";
        return db.Database.ExecuteSqlRawAsync(sql, [tenantId], ct);
    }

    private Task<int> ByTenant<T>(Guid tenantId, CancellationToken ct)
        where T : class =>
        db.Set<T>()
            .IgnoreQueryFilters()
            .Where(e => EF.Property<Guid>(e, "TenantId") == tenantId)
            .ExecuteDeleteAsync(ct);
}
