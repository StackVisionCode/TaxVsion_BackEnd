using BuildingBlocks.Results;
using TaxVision.Subscription.Application.Common;
using TaxVision.Subscription.Domain.Migrations;
using TaxVision.Subscription.Domain.Plans;
using TaxVision.Subscription.Domain.Subscriptions;

namespace TaxVision.Subscription.Application.Catalog.Revisions;

/// <summary>Cuántas oficinas pasaron ya y cuántas quedaron con aviso.</summary>
public sealed record RevisionOfficeMoveCount(int Moved, int Noticed)
{
    public override string ToString() => Noticed == 0 ? $"moved {Moved}" : $"moved {Moved}, notice {Noticed}";
}

/// <summary>
/// PW-03 (D-20): una revisión pasa ya a la edición nueva solo a las oficinas para las que nada empeora. A las que
/// pierden una función o un límite les arma una migración a la próxima renovación con 30 días de aviso: el job de
/// migraciones las agenda una por una y el aviso sale a sus administradores por el outbox.
/// </summary>
public static class RevisionOfficeMoves
{
    public const int NoticeDays = SubscriberMigration.MinNoticeDays;

    public static async Task<Result<RevisionOfficeMoveCount>> MoveAsync(
        SubscriptionPlan plan,
        Guid from,
        Guid to,
        string label,
        string revisionId,
        CatalogRevisionContext context,
        CancellationToken ct
    )
    {
        var moved = 0;
        var withNotice = new List<SubscriberMigrationOfficePlan>();
        foreach (var subscription in await context.Subscriptions.ListByPlanAcrossTenantsAsync(plan.Id, ct))
        {
            if (subscription.PlanVersionId != from)
                continue;
            var rebaselined = subscription.RebaselineVersion(
                plan,
                to,
                label,
                CatalogRevisionContext.DeployActor,
                context.NowUtc
            );
            if (rebaselined.IsFailure)
            {
                if (rebaselined.Error.Code == TenantSubscription.RebaselineWorsens.Code)
                    withNotice.Add(new SubscriberMigrationOfficePlan(subscription.TenantId, subscription.Id, null));
                continue;
            }

            moved++;
            await AuditEntryFactory.AppendAsync(
                context.TenantAudit,
                subscription.TenantId,
                nameof(TenantSubscription),
                subscription.Id,
                "subscription.version_rebaselined",
                CatalogRevisionContext.DeployActor,
                context.CorrelationId,
                new { PlanCode = plan.Code.Value, PlanVersionId = from },
                new { PlanCode = plan.Code.Value, PlanVersionId = to },
                context.CorrelationId,
                context.NowUtc,
                ct
            );
        }

        if (withNotice.Count == 0)
            return Result.Success(new RevisionOfficeMoveCount(moved, 0));
        if (context.Migrations is null)
            return Result.Failure<RevisionOfficeMoveCount>(
                new Error(
                    "CatalogRevision.MigrationsUnavailable",
                    "The revision lowers something for current offices and cannot schedule their notice."
                )
            );

        var version = plan.Versions.First(v => v.Id == to);
        var migration = SubscriberMigration.Start(
            plan.Id,
            plan.Code.Value,
            to,
            version.VersionNumber,
            SubscriberMigrationMode.AtNextRenewal,
            NoticeDays,
            onlyImprovement: false,
            $"Catalog revision {revisionId}: {label}",
            CatalogRevisionContext.DeployActor,
            withNotice,
            context.NowUtc
        );
        if (migration.IsFailure)
            return Result.Failure<RevisionOfficeMoveCount>(migration.Error);

        await context.Migrations.AddAsync(migration.Value, ct);
        return Result.Success(new RevisionOfficeMoveCount(moved, withNotice.Count));
    }
}
