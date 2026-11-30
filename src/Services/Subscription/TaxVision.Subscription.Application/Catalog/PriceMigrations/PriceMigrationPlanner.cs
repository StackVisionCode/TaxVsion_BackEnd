using BuildingBlocks.Results;
using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Application.Catalog.Confirmation;
using TaxVision.Subscription.Domain.Migrations;
using TaxVision.Subscription.Domain.Pricing;
using TaxVision.Subscription.Domain.Seats;

namespace TaxVision.Subscription.Application.Catalog.PriceMigrations;

/// <summary>
/// PRC-01: arma la vista previa de llevar a las oficinas de un add-on o tipo de asiento a su edición de precio vigente:
/// qué paga cada una hoy y pagará, desde qué renovación (la primera tras el aviso) y qué la bloquea. No cambia nada.
/// </summary>
public sealed class PriceMigrationPlanner(
    IAddOnDefinitionRepository addOns,
    ISeatPricingRepository seatPricing,
    IPriceHoldingsAcrossTenants holdings
)
{
    public async Task<Result<PriceMigrationPreview>> PreviewAsync(
        PriceConceptKind kind,
        string key,
        int noticeDays,
        DateTime nowUtc,
        CancellationToken ct
    )
    {
        if (noticeDays is < PriceMigration.MinNoticeDays or > PriceMigration.MaxNoticeDays)
            return Fail(
                "Migration.NoticeTooShort",
                $"Offices need between {PriceMigration.MinNoticeDays} and {PriceMigration.MaxNoticeDays} days of notice before the change."
            );

        var target = await ResolveTargetAsync(kind, key, ct);
        if (target.IsFailure)
            return Result.Failure<PriceMigrationPreview>(target.Error);

        var offices = PriceMigrationOffices.Preview(
            await HoldingsOfAsync(target.Value, ct),
            target.Value.Edition,
            nowUtc.AddDays(noticeDays)
        );
        return Result.Success(Build(target.Value, noticeDays, offices));
    }

    /// <summary>La edición vigente del add-on (por Id) o del tipo de asiento (por nombre).</summary>
    public async Task<Result<PriceMigrationTarget>> ResolveTargetAsync(
        PriceConceptKind kind,
        string key,
        CancellationToken ct
    ) =>
        kind switch
        {
            PriceConceptKind.AddOn => await AddOnTargetAsync(key, ct),
            PriceConceptKind.Seat => await SeatTargetAsync(key, ct),
            _ => Result.Failure<PriceMigrationTarget>(
                new Error("PriceMigration.UsePlanMigration", "Plan prices move with a subscriber migration.")
            ),
        };

    private async Task<Result<PriceMigrationTarget>> AddOnTargetAsync(string key, CancellationToken ct)
    {
        var definition = Guid.TryParse(key, out var id) ? await addOns.GetByIdAsync(id, ct) : null;
        if (definition is null)
            return NoTarget("AddOn.NotFound", "Add-on does not exist.");
        if (definition.CurrentPriceEditionId is not { } editionId)
            return NoTarget("PriceMigration.NoEdition", "The add-on has no price edition yet.");

        var edition = new CurrentPriceEdition(editionId, definition.PriceVersion, definition.ContractedPriceFor);
        return Result.Success(
            new PriceMigrationTarget(
                PriceConceptKind.AddOn,
                definition.Id,
                definition.Code.Value,
                definition.Name,
                edition
            )
        );
    }

    private async Task<Result<PriceMigrationTarget>> SeatTargetAsync(string key, CancellationToken ct)
    {
        if (!Enum.TryParse<SeatType>(key, ignoreCase: true, out var seatType))
            return NoTarget("Seat.InvalidType", "Unknown seat type.");
        var pricing = await seatPricing.GetAsync(ct);
        if (pricing is null)
            return NoTarget("SeatPricing.NotFound", "Seat pricing catalog does not exist.");
        var contracted = pricing.ContractedPriceFor(seatType);
        if (contracted.EditionId is not { } editionId)
            return NoTarget("PriceMigration.NoEdition", "The seat type has no price edition yet.");

        var edition = new CurrentPriceEdition(editionId, pricing.EditionVersionFor(seatType), _ => contracted);
        return Result.Success(
            new PriceMigrationTarget(
                PriceConceptKind.Seat,
                pricing.Id,
                seatType.ToString(),
                SeatTypeNames.Of(seatType),
                edition
            )
        );
    }

    private async Task<IReadOnlyList<IPricedHolding>> HoldingsOfAsync(
        PriceMigrationTarget target,
        CancellationToken ct
    ) =>
        target.Kind == PriceConceptKind.AddOn
            ? await holdings.ListLiveAddOnsAsync(target.ConceptId, ct)
            : await holdings.ListLiveSeatsAsync(Enum.Parse<SeatType>(target.Code), ct);

    private static PriceMigrationPreview Build(
        PriceMigrationTarget target,
        int noticeDays,
        IReadOnlyList<PriceMigrationOfficePreview> offices
    ) =>
        new(
            target.Kind.ToString(),
            target.ConceptId,
            target.Code,
            target.Name,
            target.Edition.Id,
            target.Edition.Version,
            noticeDays,
            offices,
            CatalogConfirmation.Token(
                "price-migration",
                target.Kind,
                target.ConceptId,
                target.Code,
                target.Edition.Id,
                noticeDays,
                string.Join(',', offices.Select(office => $"{office.TenantId}:{office.BlockedReason}"))
            )
        );

    private static Result<PriceMigrationTarget> NoTarget(string code, string message) =>
        Result.Failure<PriceMigrationTarget>(new Error(code, message));

    private static Result<PriceMigrationPreview> Fail(string code, string message) =>
        Result.Failure<PriceMigrationPreview>(new Error(code, message));
}
