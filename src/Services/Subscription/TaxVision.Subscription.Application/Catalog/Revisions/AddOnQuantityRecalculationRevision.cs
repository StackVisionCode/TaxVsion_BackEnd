using BuildingBlocks.Results;

namespace TaxVision.Subscription.Application.Catalog.Revisions;

/// <summary>
/// D6 (2026-12-01): la foto ya suma cada unidad de un add-on con regla Sum. Esta revisión no toca el catálogo; su aviso
/// de despliegue recalcula y republica la foto de todas las oficinas, así quien compró varias unidades recibe lo que
/// pagó. Idempotente: se aplica una sola vez.
/// </summary>
public sealed class AddOnQuantityRecalculationRevision : ICatalogRevision
{
    public string Id => "2026-12-01-addon-quantity-recalculation";

    public string Description => "Recalculate every office so add-ons bought by quantity grant each unit.";

    public Task<Result<string>> ApplyAsync(CatalogRevisionContext context, CancellationToken ct) =>
        Task.FromResult(Result.Success("no catalog change; the follow-up recalculates every office"));
}
