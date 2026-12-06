using BuildingBlocks.Common;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Application.Catalog.Audit;
using TaxVision.Subscription.Application.Platform;
using TaxVision.Subscription.Domain.Catalog;
using Wolverine;

namespace TaxVision.Subscription.Application.Catalog.PriceMigrations;

/// <summary>Cancela una migración de precio: el job desagenda lo que todavía no entró. Exige motivo.</summary>
public static class CancelPriceMigrationHandler
{
    public static async Task<Result> Handle(
        CancelPriceMigrationCommand command,
        IPriceMigrationRepository migrations,
        IUnitOfWork unitOfWork,
        ICatalogAuditLog audit,
        ICorrelationContext correlation,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var migration = await migrations.GetForUpdateAsync(command.MigrationId, ct);
        if (migration is null)
            return Result.Failure(new Error("Migration.NotFound", "Migration not found."));

        var before = migration.Status.ToString();
        var nowUtc = DateTime.UtcNow;
        var cancelled = migration.Cancel(command.ActorUserId, command.Reason ?? string.Empty, nowUtc);
        if (cancelled.IsFailure)
            return cancelled;

        var target = new CatalogAuditTarget("PriceMigration", migration.Id, migration.ConceptCode);
        var operatorAudit = SubscriptionOperatorAudit.ForCatalog(
            command.Operator,
            "price_migration.cancelled",
            target,
            command.Reason,
            new { code = migration.ConceptCode, status = migration.Status.ToString() }
        );
        if (operatorAudit.IsFailure)
            return operatorAudit;

        await CatalogAudit.RecordIfChangedAsync(
            audit,
            CatalogAuditActor.ForUser(command.ActorUserId),
            "price_migration.cancelled",
            target,
            new { Status = before },
            new { Status = migration.Status.ToString() },
            command.Reason,
            correlation.CorrelationId,
            nowUtc,
            ct
        );
        await unitOfWork.SaveChangesAsync(ct);
        await SubscriptionOperatorAudit.PublishAsync(bus, operatorAudit.Value);
        return Result.Success();
    }
}
