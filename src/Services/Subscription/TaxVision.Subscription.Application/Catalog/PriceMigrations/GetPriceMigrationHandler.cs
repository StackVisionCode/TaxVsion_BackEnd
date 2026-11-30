using BuildingBlocks.Results;
using TaxVision.Subscription.Application.Abstractions;

namespace TaxVision.Subscription.Application.Catalog.PriceMigrations;

public static class GetPriceMigrationHandler
{
    public static async Task<Result<PriceMigrationResponse>> Handle(
        GetPriceMigrationQuery query,
        IPriceMigrationRepository migrations,
        CancellationToken ct
    )
    {
        var migration = await migrations.GetAsync(query.MigrationId, ct);
        if (migration is null)
            return Result.Failure<PriceMigrationResponse>(new Error("Migration.NotFound", "Migration not found."));

        return Result.Success(
            new PriceMigrationResponse(
                migration.Id,
                migration.ConceptKind.ToString(),
                migration.ConceptId,
                migration.ConceptCode,
                migration.ConceptName,
                migration.ToEditionId,
                migration.ToEditionVersion,
                migration.NoticeDays,
                migration.Reason,
                migration.Status.ToString(),
                migration.CreatedAtUtc,
                migration.CompletedAtUtc,
                migration.CancelledAtUtc,
                migration
                    .Offices.GroupBy(office => office.Outcome.ToString())
                    .ToDictionary(group => group.Key, group => group.Count()),
                [
                    .. migration
                        .Offices.OrderBy(office => office.TenantId)
                        .Select(office => new PriceMigrationOfficeResponse(
                            office.TenantId,
                            office.Outcome.ToString(),
                            office.Detail,
                            office.EffectiveAtUtc,
                            office.ProcessedAtUtc
                        )),
                ]
            )
        );
    }
}
