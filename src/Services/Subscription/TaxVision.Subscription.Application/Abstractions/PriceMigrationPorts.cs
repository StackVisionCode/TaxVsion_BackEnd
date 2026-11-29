using TaxVision.Subscription.Domain.AddOns;
using TaxVision.Subscription.Domain.Migrations;
using TaxVision.Subscription.Domain.Seats;

namespace TaxVision.Subscription.Application.Abstractions;

/// <summary>
/// Lecturas entre oficinas para la vista previa de impacto y la migración de precio (solo el admin de plataforma):
/// los add-ons de una definición y los asientos de un tipo que siguen renovando. Cruza tenants a propósito.
/// </summary>
public interface IPriceHoldingsAcrossTenants
{
    Task<IReadOnlyList<TenantAddOn>> ListLiveAddOnsAsync(Guid addOnDefinitionId, CancellationToken ct = default);

    Task<IReadOnlyList<SubscriptionSeat>> ListLiveSeatsAsync(SeatType seatType, CancellationToken ct = default);
}

/// <summary>Las ediciones de precio son inmutables: se leen por Id (el job las necesita al agendar).</summary>
public interface IPriceEditionReads
{
    Task<AddOnPriceEdition?> GetAddOnEditionAsync(Guid editionId, CancellationToken ct = default);

    Task<SeatPriceEdition?> GetSeatEditionAsync(Guid editionId, CancellationToken ct = default);
}

public interface IPriceMigrationRepository
{
    Task AddAsync(PriceMigration migration, CancellationToken ct = default);

    Task<PriceMigration?> GetAsync(Guid migrationId, CancellationToken ct = default);

    Task<PriceMigration?> GetForUpdateAsync(Guid migrationId, CancellationToken ct = default);

    /// <summary>Migraciones con oficinas por agendar (corriendo) o por desagendar (canceladas).</summary>
    Task<IReadOnlyList<PriceMigration>> ListWithWorkAsync(CancellationToken ct = default);
}
