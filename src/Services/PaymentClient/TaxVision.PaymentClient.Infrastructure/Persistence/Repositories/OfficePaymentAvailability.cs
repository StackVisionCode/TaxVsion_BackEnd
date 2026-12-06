using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using TaxVision.PaymentClient.Application.Abstractions;
using TaxVision.PaymentClient.Domain.RateLimiting;

namespace TaxVision.PaymentClient.Infrastructure.Persistence.Repositories;

// Misma regla que el filtro de los recurrentes (TenantRecurringPaymentRepository). Lo público corre sin
// tenant ambiental: IgnoreQueryFilters con el tenant explícito.
public sealed class OfficePaymentAvailability(PaymentClientDbContext db) : IOfficePaymentAvailability
{
    public async Task<bool> AcceptsPaymentsAsync(Guid tenantId, CancellationToken ct = default)
    {
        var cannotOperate = await db
            .Tenants.AsNoTracking()
            .AnyAsync(tenant => tenant.Id == tenantId && !(tenant.IsActive && tenant.Kind == TenantKind.Customer), ct);
        if (cannotOperate)
            return false;

        var withoutPlan = await db
            .TenantPlanCodeProjections.AsNoTracking()
            .IgnoreQueryFilters()
            .AnyAsync(
                projection =>
                    projection.TenantId == tenantId
                    && projection.EnabledModulesJson == TenantPlanCodeProjection.NoModulesJson,
                ct
            );
        return !withoutPlan;
    }
}
