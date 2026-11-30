using BuildingBlocks.Results;
using TaxVision.Subscription.Application.Common;
using TaxVision.Subscription.Domain.Entitlements;
using TaxVision.Subscription.Domain.Plans;
using TaxVision.Subscription.Domain.ValueObjects;

namespace TaxVision.Subscription.Application.Catalog.Revisions;

/// <summary>
/// Decisión del dueño (2026-11-30): las oficinas Enterprise que siguen en una edición anterior (otros términos, así que
/// no se re-anclan) reciben ya los documentos con IA ilimitados como excepción sin vencimiento. No toca su
/// almacenamiento ni sus términos. Una excepción puesta por una persona se respeta; una de un despliegue anterior se
/// actualiza. Idempotente.
/// </summary>
public sealed class EnterpriseAiDocumentsForCurrentOfficesRevision : ICatalogRevision
{
    private const string Reason = "Enterprise includes unlimited AI documents (2026-11-30).";

    public string Id => "2026-11-30-enterprise-ai-documents-unlimited-current-offices";

    public string Description => "Give Enterprise offices on an older edition unlimited AI documents now.";

    public async Task<Result<string>> ApplyAsync(CatalogRevisionContext context, CancellationToken ct)
    {
        if (context.Overrides is null)
            return Result.Failure<string>(
                new Error("CatalogRevision.OverridesUnavailable", "Tenant overrides are not available to the revision.")
            );

        var listed = (await context.Plans.GetAllAsync(ct)).FirstOrDefault(plan => plan.Code.Value == "enterprise");
        var published = listed?.GetPublishedVersion();
        if (listed is null || published is null)
            return Result.Success("enterprise: no published edition");

        var key = EntitlementKey.Create(FinancialInsightsEntitlementCatalog.DocumentsPerMonth).Value;
        var value = EnterpriseAiDocumentsRevision.DocumentsPerMonth;
        var granted = 0;
        var kept = 0;
        foreach (var subscription in await context.Subscriptions.ListByPlanAcrossTenantsAsync(listed.Id, ct))
        {
            if (subscription.PlanVersionId == published.Id)
                continue;
            var existing = await context.Overrides.GetForUpdateAsync(subscription.TenantId, key.Value, ct);
            if (
                existing is not null
                && (existing.CreatedBy != CatalogRevisionContext.DeployActor || existing.Value == value)
            )
            {
                kept++;
                continue;
            }
            if (existing is not null)
            {
                var changed = existing.Change(value, Reason, null, CatalogRevisionContext.DeployActor, context.NowUtc);
                if (changed.IsFailure)
                    return Result.Failure<string>(changed.Error);
                await AuditEntryFactory.AppendAsync(
                    context.TenantAudit,
                    subscription.TenantId,
                    nameof(TenantEntitlementOverride),
                    existing.Id,
                    "TenantEntitlementOverride.Changed",
                    CatalogRevisionContext.DeployActor,
                    context.CorrelationId,
                    before: (object?)null,
                    after: new { Key = key.Value, Value = value },
                    Reason,
                    context.NowUtc,
                    ct
                );
                granted++;
                continue;
            }

            var item = TenantEntitlementOverride.Grant(
                subscription.TenantId,
                key,
                EntitlementValueType.Int,
                value,
                Reason,
                expiresAtUtc: null,
                CatalogRevisionContext.DeployActor,
                context.NowUtc
            );
            if (item.IsFailure)
                return Result.Failure<string>(item.Error);

            await context.Overrides.AddAsync(item.Value, ct);
            await AuditEntryFactory.AppendAsync(
                context.TenantAudit,
                subscription.TenantId,
                nameof(TenantEntitlementOverride),
                item.Value.Id,
                "TenantEntitlementOverride.Granted",
                CatalogRevisionContext.DeployActor,
                context.CorrelationId,
                before: (object?)null,
                after: new { Key = key.Value, Value = value },
                Reason,
                context.NowUtc,
                ct
            );
            granted++;
        }

        return Result.Success($"enterprise: granted {granted}; kept existing {kept}");
    }
}
