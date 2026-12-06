using BuildingBlocks.Domain;
using BuildingBlocks.Results;
using TaxVision.Subscription.Domain.Catalog;
using TaxVision.Subscription.Domain.Entitlements;
using TaxVision.Subscription.Domain.Pricing;
using TaxVision.Subscription.Domain.ValueObjects;

namespace TaxVision.Subscription.Domain.AddOns;

/// <summary>
/// Catálogo de un add-on disponible en la plataforma (ej. storage extra, firma premium).
/// A diferencia de <c>SubscriptionPlan</c> no está versionado: sus features/entitlements/
/// precios se editan añadiendo entradas mientras está en Draft y quedan fijos al publicar.
/// </summary>
public sealed class AddOnDefinition : BaseEntity
{
    private readonly List<AddOnFeature> _features = [];
    private readonly List<AddOnEntitlementDefinition> _entitlements = [];
    private readonly List<AddOnPriceTier> _priceTiers = [];
    private readonly List<AddOnPriceEdition> _priceEditions = [];
    private readonly List<BillingCycle> _supportedBillingCycles = [];
    private readonly List<string> _prerequisitesAll = [];
    private readonly List<string> _prerequisitesAny = [];

    public AddOnCode Code { get; private set; } = null!;
    public string Name { get; private set; } = default!;
    public string Description { get; private set; } = default!;
    public string Category { get; private set; } = default!;
    public AddOnDefinitionStatus Status { get; private set; }
    public bool AllowMultipleInstances { get; private set; }

    /// <summary>CAT-F3.1 — grupo mutuamente exclusivo (<c>null</c> = sin exclusividad). Dos add-ons con
    /// el mismo <see cref="MutexGroup"/> no pueden coexistir activos en el mismo tenant: comprar uno
    /// requiere cancelar el otro primero. Usado para storage packs (small/medium/large comparten
    /// grupo <c>storage</c>) — un tenant tiene UN tamaño de storage, no acumula tres.</summary>
    public string? MutexGroup { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    /// <summary>PRC-01: la edición de precio vigente (la que copian las compras nuevas) y su número.</summary>
    public Guid? CurrentPriceEditionId { get; private set; }
    public int PriceVersion { get; private set; }

    /// <summary>COM-017: nombre y descripción en/es; null = se muestran <see cref="Name"/> y <see cref="Description"/>.</summary>
    public LocalizedLabel? Labels { get; private set; }

    /// <summary>Unidades máximas en una compra; null = sin tope propio.</summary>
    public int? MaxQuantityPerPurchase { get; private set; }

    /// <summary>Orden de presentación (menor primero).</summary>
    public int SortOrder { get; private set; }

    /// <summary>Grupo en que se pinta (p. ej. <c>storage</c>); null = el de <see cref="Category"/>.</summary>
    public string? DisplayCategory { get; private set; }

    /// <summary>Lo que la oficina debe tener para que el add-on se ofrezca y se venda.</summary>
    public AddOnPrerequisiteSet Prerequisites =>
        AddOnPrerequisiteSet.FromStored([.. _prerequisitesAll], [.. _prerequisitesAny]);

    [UserReference(UserReferenceKind.Provenance)]
    public Guid CreatedBy { get; private set; }

    [UserReference(UserReferenceKind.Provenance)]
    public Guid UpdatedBy { get; private set; }

    public IReadOnlyCollection<AddOnFeature> Features => _features;
    public IReadOnlyCollection<AddOnEntitlementDefinition> Entitlements => _entitlements;
    public IReadOnlyCollection<AddOnPriceTier> PriceTiers => _priceTiers;

    /// <summary>Ediciones abiertas en esta unidad de trabajo (el historial completo se lee aparte).</summary>
    public IReadOnlyCollection<AddOnPriceEdition> PriceEditions => _priceEditions;
    public IReadOnlyCollection<BillingCycle> SupportedBillingCycles => _supportedBillingCycles;

    private AddOnDefinition() { }

    public static Result<AddOnDefinition> Create(
        AddOnCode code,
        string name,
        string description,
        string category,
        bool allowMultipleInstances,
        IReadOnlyCollection<BillingCycle> supportedBillingCycles,
        Guid actorUserId,
        DateTime nowUtc,
        string? mutexGroup = null
    )
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 200)
            return Result.Failure<AddOnDefinition>(
                new Error("AddOnDefinition.InvalidName", "Name is required and must be 200 characters or fewer.")
            );

        if (string.IsNullOrWhiteSpace(description) || description.Length > 2000)
        {
            return Result.Failure<AddOnDefinition>(
                new Error(
                    "AddOnDefinition.InvalidDescription",
                    "Description is required and must be 2000 characters or fewer."
                )
            );
        }

        if (supportedBillingCycles.Count == 0)
            return Result.Failure<AddOnDefinition>(
                new Error("AddOnDefinition.NoBillingCycles", "At least one billing cycle is required.")
            );

        if (mutexGroup is not null && (mutexGroup.Length == 0 || mutexGroup.Length > 32))
            return Result.Failure<AddOnDefinition>(
                new Error("AddOnDefinition.InvalidMutexGroup", "MutexGroup, when set, must be 1-32 characters.")
            );

        var definition = new AddOnDefinition
        {
            Code = code,
            Name = name,
            Description = description,
            Category = category,
            Status = AddOnDefinitionStatus.Draft,
            AllowMultipleInstances = allowMultipleInstances,
            MutexGroup = mutexGroup,
            CreatedAtUtc = nowUtc,
            UpdatedAtUtc = nowUtc,
            CreatedBy = actorUserId,
            UpdatedBy = actorUserId,
        };
        definition._supportedBillingCycles.AddRange(supportedBillingCycles);
        return Result.Success(definition);
    }

    /// <summary>Igual que <see cref="Create"/> pero con Id fijo, para el seed idempotente del catálogo.</summary>
    public static Result<AddOnDefinition> Seed(
        Guid id,
        AddOnCode code,
        string name,
        string description,
        string category,
        bool allowMultipleInstances,
        IReadOnlyCollection<BillingCycle> supportedBillingCycles,
        DateTime nowUtc,
        string? mutexGroup = null
    )
    {
        var created = Create(
            code,
            name,
            description,
            category,
            allowMultipleInstances,
            supportedBillingCycles,
            Guid.Empty,
            nowUtc,
            mutexGroup
        );
        if (created.IsFailure)
            return created;

        created.Value.Id = id;
        return created;
    }

    /// <summary>Alinea <see cref="AllowMultipleInstances"/> con el catálogo del seeder. Separado de
    /// <see cref="Seed"/> para que el reconciliador de arranque pueda migrar add-ons ya existentes a la
    /// semántica nueva (ej. storage pasó de "un tier por tenant" a "N packs apilables"). Idempotente.</summary>
    public void SetAllowMultipleInstances(bool allow)
    {
        AllowMultipleInstances = allow;
    }

    /// <summary>True si este add-on es de tipo módulo (features <c>module.*</c>) y TODOS sus módulos ya
    /// los cubre el plan destino, sin aportar cuota aditiva (Sum/Max) — entonces se absorbe en el upgrade.
    /// Un add-on con entitlements aditivos sigue sumando valor y NO se absorbe.</summary>
    public bool IsAbsorbedByPlanModules(IReadOnlyCollection<string> planModuleKeys)
    {
        foreach (var entitlement in _entitlements)
        {
            if (entitlement.MergeStrategy is AddOnMergeStrategy.Sum or AddOnMergeStrategy.Max)
                return false;
        }

        var hasModuleFeature = false;
        foreach (var feature in _features)
        {
            if (!feature.Enabled || !feature.FeatureKey.Value.StartsWith("module.", StringComparison.Ordinal))
                continue;

            hasModuleFeature = true;
            if (!planModuleKeys.Contains(feature.FeatureKey.Value))
                return false;
        }

        return hasModuleFeature;
    }

    /// <summary>Claves que concede: features encendidas y entitlements.</summary>
    public IReadOnlyList<string> GrantedKeys =>
        [
            .. _features
                .Where(feature => feature.Enabled)
                .Select(feature => feature.FeatureKey.Value)
                .Concat(_entitlements.Select(entitlement => entitlement.Key.Value))
                .Distinct(StringComparer.Ordinal),
        ];

    /// <summary>Todo lo que concede está en pausa: no se vende ni se cobra. Sin nada concedido, nunca.</summary>
    public bool IsFullyPausedBy(IReadOnlySet<string> pausedKeys)
    {
        var granted = GrantedKeys;
        return granted.Count > 0 && granted.All(pausedKeys.Contains);
    }

    /// <summary>Lo que concede y está en pausa ("Coming soon" en un paquete que sigue a la venta).</summary>
    public IReadOnlyList<string> PausedCapabilities(IReadOnlySet<string> pausedKeys) =>
        [.. GrantedKeys.Where(pausedKeys.Contains)];

    /// <summary>
    /// F8: la edición ya da todo lo que concede este add-on (feature en True, cuota o capacidad ilimitada), así que
    /// comprarlo no aporta nada. Un add-on que no concede nada nunca se da por cubierto.
    /// </summary>
    public bool IsCoveredBy(IReadOnlyDictionary<string, string> editionValues)
    {
        var grants = 0;
        foreach (var feature in _features)
        {
            if (!feature.Enabled)
                continue;
            grants++;
            if (!IsTrue(editionValues, feature.FeatureKey.Value))
                return false;
        }

        foreach (var entitlement in _entitlements)
        {
            grants++;
            var covered = entitlement.MergeStrategy switch
            {
                AddOnMergeStrategy.Or => IsTrue(editionValues, entitlement.Key.Value),
                AddOnMergeStrategy.Sum or AddOnMergeStrategy.Max => IsUnlimited(editionValues, entitlement.Key.Value),
                _ => false,
            };
            if (!covered)
                return false;
        }

        return grants > 0;
    }

    /// <summary>Solo concede features (regla Or): se puede absorber al cambiar a un plan que ya las trae.</summary>
    public bool GrantsOnlyFeatures
    {
        get
        {
            foreach (var entitlement in _entitlements)
                if (entitlement.MergeStrategy != AddOnMergeStrategy.Or)
                    return false;
            return _features.Count + _entitlements.Count > 0;
        }
    }

    /// <summary>
    /// Suma una feature (regla Or) a un add-on ya publicado, p. ej. Mileage concede la app del cliente (APP-005). Solo
    /// suma: quien ya lo tiene gana la feature. Idempotente: si ya la concede, devuelve <c>false</c>.
    /// </summary>
    public Result<bool> GrantFeatureAlso(EntitlementKey key, Guid actorUserId, DateTime nowUtc)
    {
        foreach (var entitlement in _entitlements)
            if (entitlement.Key.Value == key.Value)
                return Result.Success(false);

        var grant = AddOnEntitlementDefinition.Create(
            Id,
            key,
            EntitlementValueType.Bool,
            true.ToString(),
            AddOnMergeStrategy.Or
        );
        if (grant.IsFailure)
            return Result.Failure<bool>(grant.Error);

        _entitlements.Add(grant.Value);
        Touch(actorUserId, nowUtc);
        return Result.Success(true);
    }

    /// <summary>
    /// Ajustes de venta de un borrador: compra múltiple, tope por compra, grupo excluyente, requisitos, grupo visible
    /// y orden. Publicado ya no cambia (D3).
    /// </summary>
    public Result ConfigureDraft(AddOnDraftSettings settings, Guid actorUserId, DateTime nowUtc)
    {
        var guard = EnsureDraft();
        if (guard.IsFailure)
            return guard;
        var valid = settings.Validate();
        if (valid.IsFailure)
            return valid;
        if (settings.AllowMultipleInstances && !GrantsOnlyAdditiveQuota)
            return Result.Failure(
                new Error(
                    "AddOn.MultipleNeedsSum",
                    "Only an add-on whose grants all add per unit (Sum) can be bought more than once."
                )
            );

        AllowMultipleInstances = settings.AllowMultipleInstances;
        MaxQuantityPerPurchase = settings.MaxQuantityPerPurchase;
        MutexGroup = settings.MutexGroup;
        DisplayCategory = settings.DisplayCategory;
        SortOrder = settings.SortOrder;
        ReplacePrerequisites(settings.Prerequisites);
        Touch(actorUserId, nowUtc);
        return Result.Success();
    }

    /// <summary>Cambia cuánto concede una clave de un borrador. Lo que concede un add-on publicado no cambia (D3).</summary>
    public Result ChangeGrantAmount(string key, string amount, Guid actorUserId, DateTime nowUtc)
    {
        var guard = EnsureDraft();
        if (guard.IsFailure)
            return guard;

        var current = _entitlements.FirstOrDefault(entitlement => entitlement.Key.Value == key);
        if (current is null)
            return Result.Failure(
                new Error("AddOn.GrantNotFound", "The add-on does not grant this key.").WithParams(("key", key))
            );

        if (BuildingBlocks.Entitlements.EntitlementKeyRegistry.Find(key) is { } descriptor)
        {
            var valid = QuotaAddOnGrantRules.ValidateAmount(descriptor, amount);
            if (valid.IsFailure)
                return valid;
            amount = valid.Value;
        }

        var replacement = AddOnEntitlementDefinition.Create(
            Id,
            current.Key,
            current.ValueType,
            amount,
            current.MergeStrategy
        );
        if (replacement.IsFailure)
            return replacement;

        _entitlements.Remove(current);
        _entitlements.Add(replacement.Value);
        Touch(actorUserId, nowUtc);
        return Result.Success();
    }

    /// <summary>
    /// Siembra los requisitos (revisión del catálogo) en cualquier estado, solo si todavía no tiene. Devuelve
    /// <c>false</c> si ya tenía o si no hay nada que sembrar.
    /// </summary>
    public bool SeedPrerequisites(AddOnPrerequisiteSet prerequisites, Guid actorUserId, DateTime nowUtc)
    {
        if (prerequisites.IsEmpty || !Prerequisites.IsEmpty)
            return false;
        ReplacePrerequisites(prerequisites);
        Touch(actorUserId, nowUtc);
        return true;
    }

    /// <summary>
    /// Se compra por cantidad o se repite solo si lo admite y todo lo que concede suma por unidad (Sum). Con Max, Or o
    /// Replace la cantidad no cambia lo concedido, así que se cobraría N por lo de uno: nunca se apila.
    /// </summary>
    public bool StacksByUnit => AllowMultipleInstances && GrantsOnlyAdditiveQuota;

    private bool GrantsOnlyAdditiveQuota =>
        !_features.Any(feature => feature.Enabled)
        && _entitlements.All(entitlement => entitlement.MergeStrategy == AddOnMergeStrategy.Sum);

    /// <summary>La cantidad pedida respeta la compra múltiple, la regla de lo que concede y el tope por compra.</summary>
    public Result EnsureQuantityAllowed(int quantity)
    {
        if (quantity > 1 && !AllowMultipleInstances)
            return Result.Failure(
                new Error("AddOn.MultipleInstancesNotAllowed", "This add-on does not allow more than one instance.")
            );
        if (quantity > 1 && !StacksByUnit)
            return Result.Failure(
                new Error(
                    "AddOn.QuantityNotAdditive",
                    "This add-on does not add per unit, so it cannot be bought by quantity."
                )
            );
        return MaxQuantityPerPurchase is { } max && quantity > max
            ? Result.Failure(
                new Error(
                    "AddOn.QuantityAboveMaximum",
                    "The quantity is above the maximum allowed in one purchase."
                ).WithParams(("max", max))
            )
            : Result.Success();
    }

    private void ReplacePrerequisites(AddOnPrerequisiteSet prerequisites)
    {
        _prerequisitesAll.Clear();
        _prerequisitesAll.AddRange(prerequisites.AllOf);
        _prerequisitesAny.Clear();
        _prerequisitesAny.AddRange(prerequisites.AnyOf);
    }

    /// <summary>Fija los textos en/es. Devuelve <c>false</c> si ya eran esos.</summary>
    public bool SetLabels(LocalizedLabel labels, Guid actorUserId, DateTime nowUtc)
    {
        if (labels == Labels)
            return false;
        Labels = labels;
        Touch(actorUserId, nowUtc);
        return true;
    }

    private static bool IsTrue(IReadOnlyDictionary<string, string> values, string key) =>
        values.TryGetValue(key, out var value) && bool.TryParse(value, out var flag) && flag;

    private static bool IsUnlimited(IReadOnlyDictionary<string, string> values, string key) =>
        values.TryGetValue(key, out var value)
        && BuildingBlocks.Entitlements.EntitlementValue.IsUnlimitedLiteral(value);

    /// <summary>Precio unitario del tramo que aplica al ciclo y la cantidad. El total lo calcula quien cobra (unitario × cantidad).</summary>
    public Result<Money> ResolveUnitPrice(BillingCycle billingCycle, int quantity)
    {
        foreach (var tier in _priceTiers)
        {
            if (
                tier.BillingCycle == billingCycle
                && quantity >= tier.MinQuantity
                && (tier.MaxQuantity is null || quantity <= tier.MaxQuantity)
            )
                return Result.Success(tier.UnitAmount);
        }

        return Result.Failure<Money>(
            new Error("AddOn.NoPriceTier", $"No price tier for cycle {billingCycle} and quantity {quantity}.")
        );
    }

    public Result AddFeature(AddOnFeature feature)
    {
        var guard = EnsureDraft();
        if (guard.IsFailure)
            return guard;

        _features.Add(feature);
        return Result.Success();
    }

    public Result AddEntitlementDefinition(AddOnEntitlementDefinition entitlement)
    {
        var guard = EnsureDraft();
        if (guard.IsFailure)
            return guard;

        _entitlements.Add(entitlement);
        return Result.Success();
    }

    public Result AddPriceTier(AddOnPriceTier tier)
    {
        var guard = EnsureDraft();
        if (guard.IsFailure)
            return guard;

        _priceTiers.Add(tier);
        return Result.Success();
    }

    /// <summary>
    /// PRC-01: precio nuevo = edición nueva e inmutable. Los tramos por cantidad se clonan (el primero de cada ciclo
    /// toma el precio pedido). Las compras nuevas pagan este precio; las vigentes conservan el suyo hasta una migración
    /// de precio. El mismo precio no abre edición: devuelve <c>false</c>.
    /// </summary>
    public Result<bool> RevisePrices(Money monthly, Money yearly, string? reason, Guid actorUserId, DateTime nowUtc)
    {
        var revised = RevisedTiers(monthly, yearly);
        return revised.IsFailure
            ? Result.Failure<bool>(revised.Error)
            : ReviseTiers(revised.Value, reason, actorUserId, nowUtc);
    }

    /// <summary>Los tramos que tendría la edición nueva con estos precios, sin cambiar nada (vista previa).</summary>
    public Result<IReadOnlyList<PriceTierTerms>> RevisedTiers(Money monthly, Money yearly) =>
        PriceTierRevision.Revise(CurrentTierTerms(), _supportedBillingCycles, monthly, yearly);

    /// <summary>Igual que <see cref="RevisePrices"/> con los tramos exactos (lo usa la sombra de un módulo vendible).</summary>
    public Result<bool> ReviseTiers(
        IReadOnlyList<PriceTierTerms> tiers,
        string? reason,
        Guid actorUserId,
        DateTime nowUtc
    )
    {
        if (tiers.Count == 0)
            return Result.Failure<bool>(
                new Error("AddOnDefinition.NoPriceTiers", "At least one price tier is required.")
            );

        if (PriceTierRevision.SameTerms(CurrentTierTerms(), tiers))
            return Result.Success(false);

        var replacement = new List<AddOnPriceTier>(tiers.Count);
        foreach (var terms in tiers)
        {
            // Copia propia: Money es owned type y EF no comparte una instancia entre filas.
            var amount = Money.Create(terms.UnitAmount.Amount, terms.UnitAmount.Currency);
            if (amount.IsFailure)
                return Result.Failure<bool>(amount.Error);
            var tier = AddOnPriceTier.Create(Id, terms.Cycle, terms.MinQuantity, terms.MaxQuantity, amount.Value);
            if (tier.IsFailure)
                return Result.Failure<bool>(tier.Error);
            replacement.Add(tier.Value);
        }

        _priceTiers.Clear();
        _priceTiers.AddRange(replacement);
        OpenPriceEdition(tiers, reason, actorUserId, nowUtc);
        Touch(actorUserId, nowUtc);
        return Result.Success(true);
    }

    /// <summary>Lo que guarda una compra: la edición vigente y sus dos precios para esa cantidad.</summary>
    public ContractedPrice ContractedPriceFor(int quantity)
    {
        var terms = CurrentTierTerms();
        return new ContractedPrice(
            CurrentPriceEditionId,
            PriceTierRevision.UnitPriceFor(terms, BillingCycle.Monthly, quantity),
            PriceTierRevision.UnitPriceFor(terms, BillingCycle.Yearly, quantity)
        );
    }

    private IReadOnlyList<PriceTierTerms> CurrentTierTerms()
    {
        var terms = new List<PriceTierTerms>(_priceTiers.Count);
        foreach (var tier in _priceTiers)
            terms.Add(new PriceTierTerms(tier.BillingCycle, tier.MinQuantity, tier.MaxQuantity, tier.UnitAmount));
        return terms;
    }

    private void OpenPriceEdition(
        IReadOnlyList<PriceTierTerms> tiers,
        string? reason,
        Guid actorUserId,
        DateTime nowUtc
    )
    {
        var edition = AddOnPriceEdition.Open(Id, PriceVersion + 1, tiers, reason, actorUserId, nowUtc);
        _priceEditions.Add(edition);
        PriceVersion = edition.Version;
        CurrentPriceEditionId = edition.Id;
    }

    public Result ReplaceFeatures(IReadOnlyCollection<AddOnFeature> features, Guid actorUserId, DateTime nowUtc)
    {
        if (features.Count == 0)
            return Result.Failure(new Error("AddOnDefinition.NoFeatures", "At least one feature is required."));

        if (features.Any(feature => feature.AddOnDefinitionId != Id))
            return Result.Failure(
                new Error("AddOnDefinition.FeatureMismatch", "A feature does not belong to this add-on.")
            );

        _features.Clear();
        _features.AddRange(features);
        Touch(actorUserId, nowUtc);
        return Result.Success();
    }

    public Result UpdateMetadata(string name, string description, Guid actorUserId, DateTime nowUtc)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 200)
            return Result.Failure(
                new Error("AddOnDefinition.InvalidName", "Name is required and must be 200 characters or fewer.")
            );

        if (string.IsNullOrWhiteSpace(description) || description.Length > 2000)
            return Result.Failure(
                new Error(
                    "AddOnDefinition.InvalidDescription",
                    "Description is required and must be 2000 characters or fewer."
                )
            );

        if (Name == name && Description == description)
            return Result.Success();

        Name = name;
        Description = description;
        Touch(actorUserId, nowUtc);
        return Result.Success();
    }

    public Result Publish(Guid actorUserId, DateTime nowUtc)
    {
        if (Status != AddOnDefinitionStatus.Draft)
            return Result.Failure(new Error("AddOnDefinition.InvalidTransition", $"Cannot publish from {Status}."));

        Status = AddOnDefinitionStatus.Published;
        // Publicar fija el primer precio: la edición 1.
        if (PriceVersion == 0 && _priceTiers.Count > 0)
            OpenPriceEdition(CurrentTierTerms(), "Initial price", actorUserId, nowUtc);
        Touch(actorUserId, nowUtc);
        return Result.Success();
    }

    public Result Deprecate(Guid actorUserId, DateTime nowUtc)
    {
        if (Status != AddOnDefinitionStatus.Published)
            return Result.Failure(new Error("AddOnDefinition.InvalidTransition", $"Cannot deprecate from {Status}."));

        Status = AddOnDefinitionStatus.Deprecated;
        Touch(actorUserId, nowUtc);
        return Result.Success();
    }

    public Result Restore(Guid actorUserId, DateTime nowUtc)
    {
        if (Status != AddOnDefinitionStatus.Deprecated)
            return Result.Failure(new Error("AddOnDefinition.InvalidTransition", $"Cannot restore from {Status}."));

        Status = AddOnDefinitionStatus.Published;
        Touch(actorUserId, nowUtc);
        return Result.Success();
    }

    public Result RestoreManagedModuleShadow(Guid actorUserId, DateTime nowUtc)
    {
        if (!string.Equals(Category, "module", StringComparison.OrdinalIgnoreCase))
            return Result.Failure(
                new Error("AddOnDefinition.NotModuleShadow", "Only managed module shadows can use this transition.")
            );

        if (Status == AddOnDefinitionStatus.Published)
            return Result.Success();

        Status = AddOnDefinitionStatus.Published;
        Touch(actorUserId, nowUtc);
        return Result.Success();
    }

    public Result Archive(Guid actorUserId, DateTime nowUtc)
    {
        if (Status != AddOnDefinitionStatus.Deprecated)
            return Result.Failure(
                new Error("AddOnDefinition.NotDeprecated", "Only a deprecated add-on can be archived.")
            );

        Status = AddOnDefinitionStatus.Archived;
        Touch(actorUserId, nowUtc);
        return Result.Success();
    }

    private Result EnsureDraft() =>
        Status == AddOnDefinitionStatus.Draft
            ? Result.Success()
            : Result.Failure(
                new Error("AddOnDefinition.NotDraft", "Cannot modify a published, deprecated or archived add-on.")
            );

    private void Touch(Guid actorUserId, DateTime nowUtc)
    {
        UpdatedAtUtc = nowUtc;
        UpdatedBy = actorUserId;
    }
}
