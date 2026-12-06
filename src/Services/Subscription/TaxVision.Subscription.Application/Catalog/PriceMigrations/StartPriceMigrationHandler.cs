using BuildingBlocks.Common;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Application.Catalog.Audit;
using TaxVision.Subscription.Application.Catalog.Confirmation;
using TaxVision.Subscription.Application.Platform;
using TaxVision.Subscription.Domain.Catalog;
using TaxVision.Subscription.Domain.Migrations;
using Wolverine;

namespace TaxVision.Subscription.Application.Catalog.PriceMigrations;

/// <summary>
/// PRC-01: confirma la vista previa (token vigente y motivo) y deja la migración de precio corriendo. Las oficinas las
/// agenda el job, una por transacción con outbox. Queda auditada.
/// </summary>
public static class StartPriceMigrationHandler
{
    public static async Task<Result<Guid>> Handle(
        StartPriceMigrationCommand command,
        PriceMigrationPlanner planner,
        IPriceMigrationRepository migrations,
        IUnitOfWork unitOfWork,
        ICatalogAuditLog audit,
        ICorrelationContext correlation,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var request = CatalogConfirmation.ValidateRequest(command.PreviewToken, command.Reason);
        if (request.IsFailure)
            return Result.Failure<Guid>(request.Error);

        var nowUtc = DateTime.UtcNow;
        var preview = await planner.PreviewAsync(command.Kind, command.Key, command.NoticeDays, nowUtc, ct);
        if (preview.IsFailure)
            return Result.Failure<Guid>(preview.Error);
        if (!CatalogConfirmation.Matches(preview.Value.PreviewToken, command.PreviewToken!))
            return Result.Failure<Guid>(CatalogConfirmation.Stale);

        var started = Start(command, preview.Value, nowUtc);
        if (started.IsFailure)
            return Result.Failure<Guid>(started.Error);

        var operatorAudit = SubscriptionOperatorAudit.ForCatalog(
            command.Operator,
            "price_migration.started",
            Target(started.Value),
            started.Value.Reason,
            new { code = started.Value.ConceptCode, offices = started.Value.Offices.Count }
        );
        if (operatorAudit.IsFailure)
            return Result.Failure<Guid>(operatorAudit.Error);

        await migrations.AddAsync(started.Value, ct);
        await RecordAsync(audit, command.ActorUserId, started.Value, correlation.CorrelationId, nowUtc, ct);
        await unitOfWork.SaveChangesAsync(ct);
        await SubscriptionOperatorAudit.PublishAsync(bus, operatorAudit.Value);
        return Result.Success(started.Value.Id);
    }

    private static Result<PriceMigration> Start(
        StartPriceMigrationCommand command,
        PriceMigrationPreview preview,
        DateTime nowUtc
    ) =>
        PriceMigration.Start(
            command.Kind,
            preview.ConceptId,
            preview.ConceptCode,
            preview.ConceptName,
            preview.ToEditionId,
            preview.ToEditionVersion,
            preview.NoticeDays,
            command.Reason!,
            command.ActorUserId,
            [.. preview.Offices.Select(office => new PriceMigrationOfficePlan(office.TenantId, office.BlockedReason))],
            nowUtc
        );

    private static CatalogAuditTarget Target(PriceMigration migration) =>
        new("PriceMigration", migration.Id, migration.ConceptCode);

    private static Task RecordAsync(
        ICatalogAuditLog audit,
        Guid actorUserId,
        PriceMigration migration,
        string correlationId,
        DateTime nowUtc,
        CancellationToken ct
    ) =>
        CatalogAudit.RecordAsync(
            audit,
            CatalogAuditActor.ForUser(actorUserId),
            "price_migration.started",
            Target(migration),
            before: null,
            new
            {
                Concept = migration.ConceptKind.ToString(),
                migration.ConceptCode,
                ToEdition = migration.ToEditionVersion,
                migration.NoticeDays,
                Offices = migration.Offices.Count,
                Blocked = migration.Offices.Count(office => office.Outcome == SubscriberMigrationOutcome.Blocked),
            },
            migration.Reason,
            correlationId,
            nowUtc,
            ct
        );
}
