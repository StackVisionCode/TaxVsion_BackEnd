namespace TaxVision.Subscription.Application.Catalog.PriceChanges;

/// <summary>
/// Las oficinas que pagan una edición en un ciclo: cuántas, cuántas unidades y cuánto suman por renovación hoy y con el
/// precio nuevo (si se migraran). <c>EditionVersion</c> es null cuando la edición no es la vigente ni se conoce.
/// </summary>
public sealed record PriceImpactGroup(
    Guid? EditionId,
    int? EditionVersion,
    string Cycle,
    int Offices,
    int Units,
    long CurrentAmountCents,
    long NewAmountCents
);
