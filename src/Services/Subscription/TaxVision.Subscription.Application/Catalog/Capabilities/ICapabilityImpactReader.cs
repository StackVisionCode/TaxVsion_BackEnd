using TaxVision.Subscription.Domain.AddOns;

namespace TaxVision.Subscription.Application.Catalog.Capabilities;

/// <summary>Add-on que tiene una oficina, para medir el impacto de pausar o reanudar.</summary>
public sealed record OwnedAddOn(Guid TenantId, Guid AddOnDefinitionId, AddOnStatus Status);

/// <summary>Lecturas entre oficinas para la vista previa de la pausa (solo plataforma, sin seguimiento).</summary>
public interface ICapabilityImpactReader
{
    /// <summary>Oficinas cuya foto vigente tiene la clave encendida.</summary>
    Task<int> CountOfficesWithKeyOnAsync(string key, CancellationToken ct = default);

    /// <summary>Add-ons vigentes o en pausa de esas definiciones, en todas las oficinas.</summary>
    Task<IReadOnlyList<OwnedAddOn>> ListOwnedAddOnsAsync(
        IReadOnlyCollection<Guid> addOnDefinitionIds,
        CancellationToken ct = default
    );
}
