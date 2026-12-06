using BuildingBlocks.Entitlements;
using BuildingBlocks.Results;
using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Domain.Catalog;

namespace TaxVision.Subscription.Application.Catalog.Capabilities;

/// <summary>Capacidad que se puede pausar, con sus textos en/es.</summary>
public sealed record CapabilityDescriptor(
    string Key,
    string Kind,
    string NameEn,
    string DescriptionEn,
    string NameEs,
    string DescriptionEs
);

/// <summary>
/// Qué se puede pausar: las features del registro (encendidas o apagadas, como <c>access.crm_mobile</c>) y los módulos
/// comerciales. Las cuotas no (no hay "a medias") y los módulos base tampoco: sin ellos no funciona el producto.
/// </summary>
public static class CapabilityCatalog
{
    public const string NotPausableCode = "Capability.NotPausable";
    public const string FeatureKind = "feature";
    public const string ModuleKind = "module";
    private const string ModulePrefix = "module.";

    public static IReadOnlyList<CapabilityDescriptor> Pausable(IReadOnlyList<Module> modules)
    {
        var features = EntitlementKeyRegistry
            .All.Where(descriptor =>
                descriptor.Kind == EntitlementKind.Feature && !EntitlementKeyRegistry.IsModuleKey(descriptor.Key)
            )
            .Select(descriptor => new CapabilityDescriptor(
                descriptor.Key,
                FeatureKind,
                descriptor.Labels.En.Name,
                descriptor.Labels.En.Description,
                descriptor.Labels.Es.Name,
                descriptor.Labels.Es.Description
            ));

        var commercialModules = modules
            .Where(module => module.Category == ModuleCategory.Commercial)
            .Select(module => new CapabilityDescriptor(
                ModulePrefix + module.Code,
                ModuleKind,
                module.Labels?.EnName ?? module.Name,
                module.Labels?.EnDescription ?? module.Description,
                module.Labels?.EsName ?? module.Name,
                module.Labels?.EsDescription ?? module.Description
            ));

        return [.. features.Concat(commercialModules).OrderBy(capability => capability.Key, StringComparer.Ordinal)];
    }

    public static async Task<Result<CapabilityDescriptor>> FindPausableAsync(
        string? key,
        IModuleRepository modules,
        CancellationToken ct
    )
    {
        var trimmed = key?.Trim();
        var found = Pausable(await modules.GetAllAsync(ct))
            .FirstOrDefault(capability => string.Equals(capability.Key, trimmed, StringComparison.Ordinal));
        return found is null
            ? Result.Failure<CapabilityDescriptor>(
                new Error(NotPausableCode, "Only a feature or a commercial module can be paused.")
            )
            : Result.Success(found);
    }
}
