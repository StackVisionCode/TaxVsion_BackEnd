using BuildingBlocks.Results;
using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Domain.AddOns;
using TaxVision.Subscription.Domain.Catalog;

namespace TaxVision.Subscription.Application.Catalog.Capabilities;

/// <summary>Capacidades que se pueden pausar, con su estado. Solo lectura.</summary>
public sealed record ListCapabilitiesQuery;

/// <summary>Una capacidad en la consola. <see cref="Id"/> null = nunca se pausó (sin historial).</summary>
public sealed record CapabilityAdminItem(
    string Key,
    string Kind,
    string NameEn,
    string DescriptionEn,
    string NameEs,
    string DescriptionEs,
    string Status,
    DateTime? PausedAtUtc,
    string? Reason,
    DateTime? UpdatedAtUtc,
    Guid? UpdatedBy,
    Guid? Id,
    IReadOnlyList<string> AddOnCodes
);

/// <summary>Qué pasaría al pausar (o reanudar, si ya está pausada) una capacidad. No cambia nada.</summary>
public sealed record PreviewCapabilityChangeQuery(string Key);

/// <summary>
/// Impacto de pausar o reanudar: oficinas que hoy la usan, add-ons que dejan de cobrarse o vuelven, y lo que sale,
/// vuelve o queda como "Coming soon" en la tienda.
/// </summary>
public sealed record CapabilityImpactPreview(
    string Key,
    bool Pausing,
    int OfficesWithAccess,
    int AddOnsStopCharging,
    int OfficesStopCharging,
    int AddOnsResume,
    IReadOnlyList<string> RemovedFromSale,
    IReadOnlyList<string> ComingSoonIn,
    IReadOnlyList<string> ReturnToSale
);

public static class ListCapabilitiesHandler
{
    public static async Task<IReadOnlyList<CapabilityAdminItem>> Handle(
        ListCapabilitiesQuery query,
        IModuleRepository modules,
        ICapabilityAvailabilityRepository capabilities,
        IAddOnDefinitionRepository addOnDefinitions,
        CancellationToken ct
    )
    {
        var stored = (await capabilities.ListAsync(ct)).ToDictionary(c => c.Key, StringComparer.Ordinal);
        var definitions = await addOnDefinitions.GetAllAsync(ct);

        return
        [
            .. CapabilityCatalog
                .Pausable(await modules.GetAllAsync(ct))
                .Select(capability =>
                {
                    stored.TryGetValue(capability.Key, out var row);
                    return new CapabilityAdminItem(
                        capability.Key,
                        capability.Kind,
                        capability.NameEn,
                        capability.DescriptionEn,
                        capability.NameEs,
                        capability.DescriptionEs,
                        (row?.Status ?? CapabilityStatus.Available).ToString(),
                        row?.PausedAtUtc,
                        row?.Reason,
                        row?.UpdatedAtUtc,
                        row?.UpdatedBy,
                        row?.Id,
                        GrantingCodes(definitions, capability.Key)
                    );
                }),
        ];
    }

    private static IReadOnlyList<string> GrantingCodes(IReadOnlyList<AddOnDefinition> definitions, string key) =>
        [
            .. definitions
                .Where(definition =>
                    definition.Status != AddOnDefinitionStatus.Archived && definition.GrantedKeys.Contains(key)
                )
                .Select(definition => definition.Code.Value)
                .Order(StringComparer.Ordinal),
        ];
}

public static class PreviewCapabilityChangeHandler
{
    public static async Task<Result<CapabilityImpactPreview>> Handle(
        PreviewCapabilityChangeQuery query,
        IModuleRepository modules,
        ICapabilityAvailabilityRepository capabilities,
        IAddOnDefinitionRepository addOnDefinitions,
        ICapabilityImpactReader impact,
        CancellationToken ct
    )
    {
        var pausable = await CapabilityCatalog.FindPausableAsync(query.Key, modules, ct);
        if (pausable.IsFailure)
            return Result.Failure<CapabilityImpactPreview>(pausable.Error);

        var key = pausable.Value.Key;
        var before = await capabilities.GetPausedKeysAsync(ct);
        var pausing = !before.Contains(key);
        var after = new HashSet<string>(before, StringComparer.Ordinal);
        if (pausing)
            after.Add(key);
        else
            after.Remove(key);

        var definitions = (await addOnDefinitions.GetAllAsync(ct))
            .Where(definition => definition.GrantedKeys.Contains(key))
            .ToList();
        var stopping = definitions.Where(d => !d.IsFullyPausedBy(before) && d.IsFullyPausedBy(after)).ToList();
        var returning = definitions.Where(d => d.IsFullyPausedBy(before) && !d.IsFullyPausedBy(after)).ToList();
        var comingSoon = pausing ? definitions.Where(d => !d.IsFullyPausedBy(after)).ToList() : [];

        var owned = await impact.ListOwnedAddOnsAsync([.. stopping.Concat(returning).Select(d => d.Id)], ct);
        var stoppingIds = stopping.Select(d => d.Id).ToHashSet();
        var stopCharging = owned
            .Where(o =>
                stoppingIds.Contains(o.AddOnDefinitionId) && o.Status is AddOnStatus.Active or AddOnStatus.PastDue
            )
            .ToList();
        var resuming = owned.Count(o => !stoppingIds.Contains(o.AddOnDefinitionId) && o.Status == AddOnStatus.Paused);

        return Result.Success(
            new CapabilityImpactPreview(
                key,
                pausing,
                pausing ? await impact.CountOfficesWithKeyOnAsync(key, ct) : 0,
                stopCharging.Count,
                stopCharging.Select(o => o.TenantId).Distinct().Count(),
                resuming,
                OnSale(stopping),
                OnSale(comingSoon),
                OnSale(returning)
            )
        );
    }

    private static IReadOnlyList<string> OnSale(IEnumerable<AddOnDefinition> definitions) =>
        [
            .. definitions
                .Where(d => d.Status == AddOnDefinitionStatus.Published)
                .Select(d => d.Code.Value)
                .Order(StringComparer.Ordinal),
        ];
}
