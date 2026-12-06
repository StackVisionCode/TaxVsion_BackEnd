using System.Globalization;
using System.Linq;
using BuildingBlocks.Domain;
using BuildingBlocks.Results;
using TaxVision.Subscription.Domain.Catalog;
using TaxVision.Subscription.Domain.Plans.Events;
using TaxVision.Subscription.Domain.Pricing;
using TaxVision.Subscription.Domain.ValueObjects;

namespace TaxVision.Subscription.Domain.Plans;

/// <summary>
/// Catálogo de un plan comercial del SaaS. El plan en sí es estable; sus términos
/// comerciales (precio, features, límites) viven versionados en <see cref="SubscriptionPlanVersion"/>.
/// Solo una versión puede estar en <see cref="PlanVersionStatus.Published"/> a la vez.
/// "A la venta" es aparte del estado: se retira y se vuelve a vender sin tocar a quien ya lo tiene.
/// </summary>
public sealed class SubscriptionPlan : TenantlessAggregateRoot
{
    private readonly List<SubscriptionPlanVersion> _versions = [];

    public PlanCode Code { get; private set; } = null!;
    public string Name { get; private set; } = default!;
    public string Description { get; private set; } = default!;
    public PlanTier Tier { get; private set; }
    public PlanStatus Status { get; private set; }
    public bool IsOnSale { get; private set; }
    public SalesRank SalesRank { get; private set; } = SalesRank.Default;
    public bool IsFeatured { get; private set; }

    /// <summary>COM-017: nombre y descripción en/es; null = se muestran <see cref="Name"/> y <see cref="Description"/>.</summary>
    public LocalizedLabel? Labels { get; private set; }
    public byte[] RowVersion { get; private set; } = [];
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    [UserReference(UserReferenceKind.Provenance)]
    public Guid CreatedBy { get; private set; }

    [UserReference(UserReferenceKind.Provenance)]
    public Guid UpdatedBy { get; private set; }

    public IReadOnlyCollection<SubscriptionPlanVersion> Versions => _versions;

    private SubscriptionPlan() { }

    public static Result<SubscriptionPlan> Create(
        PlanCode code,
        string name,
        string description,
        PlanTier tier,
        Guid actorUserId,
        DateTime nowUtc
    )
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 200)
            return Result.Failure<SubscriptionPlan>(
                new Error("Plan.InvalidName", "Name is required and must be 200 characters or fewer.")
            );

        if (string.IsNullOrWhiteSpace(description) || description.Length > 2000)
        {
            return Result.Failure<SubscriptionPlan>(
                new Error("Plan.InvalidDescription", "Description is required and must be 2000 characters or fewer.")
            );
        }

        var plan = new SubscriptionPlan
        {
            Code = code,
            Name = name,
            Description = description,
            Tier = tier,
            Status = PlanStatus.Draft,
            CreatedAtUtc = nowUtc,
            UpdatedAtUtc = nowUtc,
            CreatedBy = actorUserId,
            UpdatedBy = actorUserId,
        };
        plan.AddDomainEvent(new PlanCreatedDomainEvent(plan.Id, code.Value, actorUserId, nowUtc));
        return Result.Success(plan);
    }

    /// <summary>
    /// Factory reservada para el catálogo inicial sembrado en el arranque del servicio
    /// (ver <c>SubscriptionPlanCatalogSeeder</c>). Reutiliza <see cref="Create"/> y solo
    /// fija un Id determinista para que el catálogo sea estable entre entornos.
    /// </summary>
    public static Result<SubscriptionPlan> Seed(
        Guid id,
        PlanCode code,
        string name,
        string description,
        PlanTier tier,
        DateTime nowUtc
    )
    {
        var created = Create(code, name, description, tier, actorUserId: Guid.Empty, nowUtc);
        if (created.IsFailure)
            return created;

        created.Value.Id = id;
        // El catálogo sembrado ya trae sus filas de rate limit (migración): no hay nada que aprovisionar.
        created.Value.ClearDomainEvents();
        return created;
    }

    public Result AddVersion(SubscriptionPlanVersion version, Guid actorUserId, DateTime nowUtc)
    {
        if (version.PlanId != Id)
            return Result.Failure(new Error("Plan.VersionMismatch", "Version does not belong to this plan."));

        _versions.Add(version);
        Touch(actorUserId, nowUtc);
        return Result.Success();
    }

    public Result PublishVersion(Guid versionId, DateTime effectiveFromUtc, Guid actorUserId, DateTime nowUtc)
    {
        var target = FindVersionById(versionId);
        if (target is null)
            return Result.Failure(new Error("Plan.VersionNotFound", "Version does not exist on this plan."));

        // Primero se valida y publica la nueva: si no se puede, la publicada sigue intacta (antes quedaba sin ninguna).
        var currentlyPublished = FindPublishedVersion();
        var publishResult = target.Publish(effectiveFromUtc, actorUserId);
        if (publishResult.IsFailure)
            return publishResult;

        if (currentlyPublished is not null && currentlyPublished.Id != target.Id)
        {
            var supersedeResult = currentlyPublished.Supersede(nowUtc);
            if (supersedeResult.IsFailure)
                return supersedeResult;
        }

        if (Status == PlanStatus.Draft)
            Status = PlanStatus.Published;

        Touch(actorUserId, nowUtc);
        return Result.Success();
    }

    public Result Deprecate(Guid actorUserId, DateTime nowUtc)
    {
        if (Status == PlanStatus.Archived)
            return Result.Failure(new Error("Plan.AlreadyArchived", "Plan is already archived."));

        // Fin de vida: deja de venderse en el mismo paso.
        WithdrawFromSale(actorUserId, nowUtc);
        Status = PlanStatus.Deprecated;
        Touch(actorUserId, nowUtc);
        return Result.Success();
    }

    /// <summary>Ofrece el plan en el listado público y en el alta. Exige una versión publicada. Idempotente.</summary>
    public Result PutOnSale(Guid actorUserId, DateTime nowUtc)
    {
        if (Status is PlanStatus.Deprecated or PlanStatus.Archived)
            return Result.Failure(new Error("Plan.NotSellable", "A deprecated or archived plan cannot be sold."));

        if (FindPublishedVersion() is null)
            return Result.Failure(new Error("Plan.NoPublishedVersion", "Plan has no published version to sell."));

        if (IsOnSale)
            return Result.Success();

        IsOnSale = true;
        Touch(actorUserId, nowUtc);
        AddDomainEvent(new PlanPutOnSaleDomainEvent(Id, Code.Value, actorUserId, nowUtc));
        return Result.Success();
    }

    /// <summary>
    /// Deja de ofrecer el plan. Quien ya lo tiene lo conserva y renueva. Idempotente. Las reglas que miran otros
    /// planes (último a la venta, plan del trial) están en <see cref="PlanSalesRules"/>.
    /// </summary>
    public Result WithdrawFromSale(Guid actorUserId, DateTime nowUtc)
    {
        if (!IsOnSale)
            return Result.Success();

        IsOnSale = false;
        Touch(actorUserId, nowUtc);
        AddDomainEvent(new PlanWithdrawnFromSaleDomainEvent(Id, Code.Value, actorUserId, nowUtc));
        return Result.Success();
    }

    public Result SetSalesRank(SalesRank rank, Guid actorUserId, DateTime nowUtc)
    {
        if (SalesRank == rank)
            return Result.Success();

        var previous = SalesRank.Value;
        SalesRank = rank;
        Touch(actorUserId, nowUtc);
        AddDomainEvent(new PlanSalesRankChangedDomainEvent(Id, Code.Value, previous, rank.Value, actorUserId, nowUtc));
        return Result.Success();
    }

    public Result SetFeatured(bool isFeatured, Guid actorUserId, DateTime nowUtc)
    {
        if (IsFeatured == isFeatured)
            return Result.Success();

        IsFeatured = isFeatured;
        Touch(actorUserId, nowUtc);
        AddDomainEvent(new PlanFeaturedChangedDomainEvent(Id, Code.Value, isFeatured, actorUserId, nowUtc));
        return Result.Success();
    }

    /// <summary>Fija los textos en/es. Devuelve <c>false</c> si ya eran esos.</summary>
    public bool SetLabels(LocalizedLabel labels, Guid actorUserId, DateTime nowUtc)
    {
        if (labels == Labels)
            return false;
        Labels = labels;
        UpdatedAtUtc = nowUtc;
        UpdatedBy = actorUserId;
        return true;
    }

    /// <summary>CAT-F2.3 — autoría: edita Name/Description del plan. El código, el tier y la lista de
    /// versiones no se tocan por acá — un cambio de tier es un plan nuevo (publicar un plan distinto)
    /// y una revisión de módulos/precios usa <see cref="ReviseModules"/>/<see cref="RevisePrices"/>.</summary>
    public Result UpdateMetadata(string name, string description, Guid actorUserId, DateTime nowUtc)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 200)
            return Result.Failure(
                new Error("Plan.InvalidName", "Name is required and must be 200 characters or fewer.")
            );

        if (string.IsNullOrWhiteSpace(description) || description.Length > 2000)
            return Result.Failure(
                new Error("Plan.InvalidDescription", "Description is required and must be 2000 characters or fewer.")
            );

        if (Status == PlanStatus.Archived)
            return Result.Failure(new Error("Plan.AlreadyArchived", "Archived plans cannot be renamed."));

        if (Name == name && Description == description)
            return Result.Success();

        Name = name;
        Description = description;
        Touch(actorUserId, nowUtc);
        return Result.Success();
    }

    public Result Archive(Guid actorUserId, DateTime nowUtc)
    {
        if (Status != PlanStatus.Deprecated)
            return Result.Failure(new Error("Plan.NotDeprecated", "Only a deprecated plan can be archived."));

        Status = PlanStatus.Archived;
        Touch(actorUserId, nowUtc);
        return Result.Success();
    }

    /// <summary>
    /// Publica una versión nueva idéntica a la actual pero con otro conjunto de módulos (module.*),
    /// superando la anterior. Una versión publicada es inmutable, por eso se versiona en vez de editar.
    /// Los límites, precios y features no-módulo se conservan.
    /// </summary>
    /// <summary>
    /// Abre la edición borrador N+1 como copia de la publicada (entitlements, features y precios), para cambiar solo
    /// lo que haga falta. Sin edición publicada nace vacía. Ciclos vacíos = los de la publicada.
    /// </summary>
    public Result<SubscriptionPlanVersion> OpenDraft(
        int trialDaysDefault,
        IReadOnlyCollection<BillingCycle> cycles,
        Guid actorUserId,
        DateTime nowUtc
    )
    {
        var published = FindPublishedVersion();
        var nextVersion = _versions.Count == 0 ? 1 : _versions.Max(version => version.VersionNumber) + 1;
        var supported = cycles.Count > 0 ? cycles.ToArray() : published?.SupportedBillingCycles.ToArray() ?? [];
        var draft = SubscriptionPlanVersion.Create(Id, nextVersion, trialDaysDefault, supported);
        if (draft.IsFailure)
            return draft;

        var version = draft.Value;
        if (published is not null)
        {
            foreach (var entitlement in published.Entitlements)
            {
                var clone = PlanEntitlementDefinition.Create(
                    version.Id,
                    entitlement.Key,
                    entitlement.ValueType,
                    entitlement.DefaultValue,
                    entitlement.Description
                );
                if (clone.IsFailure)
                    return Result.Failure<SubscriptionPlanVersion>(clone.Error);
                version.AddEntitlementDefinition(clone.Value);
            }

            foreach (var feature in published.Features)
            {
                var clone = PlanFeature.Create(
                    version.Id,
                    feature.FeatureKey,
                    feature.DefaultEnabled,
                    feature.Description
                );
                if (clone.IsFailure)
                    return Result.Failure<SubscriptionPlanVersion>(clone.Error);
                version.AddFeature(clone.Value);
            }

            foreach (var tier in published.PriceTiers.Where(tier => supported.Contains(tier.BillingCycle)))
            {
                // UnitAmount es owned type: se clona el Money, no se reusa la instancia.
                var amount = Money.Create(tier.UnitAmount.Amount, tier.UnitAmount.Currency);
                if (amount.IsFailure)
                    return Result.Failure<SubscriptionPlanVersion>(amount.Error);
                var clone = PlanPriceTier.Create(
                    version.Id,
                    tier.BillingCycle,
                    tier.MinQuantity,
                    tier.MaxQuantity,
                    amount.Value
                );
                if (clone.IsFailure)
                    return Result.Failure<SubscriptionPlanVersion>(clone.Error);
                version.AddPriceTier(clone.Value);
            }
        }

        var added = AddVersion(version, actorUserId, nowUtc);
        return added.IsFailure ? Result.Failure<SubscriptionPlanVersion>(added.Error) : Result.Success(version);
    }

    /// <summary>
    /// Número de la próxima edición: la mayor existente + 1, no la publicada + 1. Por encima de la publicada puede
    /// haber ediciones heredadas o borradores, y repetir su número rompe el índice único (PlanId, VersionNumber).
    /// </summary>
    private int NextVersionNumber() => _versions.Count == 0 ? 1 : _versions.Max(version => version.VersionNumber) + 1;

    /// <param name="publish">false: deja la edición nueva en borrador (V2-F6-L12); si ya hay uno, no abre otro.</param>
    public Result ReviseModules(
        IReadOnlyCollection<string> modules,
        Guid actorUserId,
        DateTime nowUtc,
        bool publish = true
    )
    {
        var published = FindPublishedVersion();
        if (published is null)
            return Result.Failure(new Error("Plan.NoPublishedVersion", "Plan has no published version to revise."));
        if (!publish && HasDraftEdition)
            return Result.Success();

        var draft = SubscriptionPlanVersion.Create(
            Id,
            NextVersionNumber(),
            published.TrialDaysDefault,
            published.SupportedBillingCycles.ToArray()
        );
        if (draft.IsFailure)
            return Result.Failure(draft.Error);

        var version = draft.Value;

        foreach (var entitlement in published.Entitlements)
        {
            var clone = PlanEntitlementDefinition.Create(
                version.Id,
                entitlement.Key,
                entitlement.ValueType,
                entitlement.DefaultValue,
                entitlement.Description
            );
            if (clone.IsFailure)
                return Result.Failure(clone.Error);
            version.AddEntitlementDefinition(clone.Value);
        }

        foreach (var tier in published.PriceTiers)
        {
            // UnitAmount es owned type: hay que clonar el Money, no reusar la instancia del tier viejo.
            var amount = Money.Create(tier.UnitAmount.Amount, tier.UnitAmount.Currency);
            if (amount.IsFailure)
                return Result.Failure(amount.Error);
            var clone = PlanPriceTier.Create(
                version.Id,
                tier.BillingCycle,
                tier.MinQuantity,
                tier.MaxQuantity,
                amount.Value
            );
            if (clone.IsFailure)
                return Result.Failure(clone.Error);
            version.AddPriceTier(clone.Value);
        }

        foreach (var feature in published.Features)
        {
            if (feature.FeatureKey.Value.StartsWith("module.", StringComparison.Ordinal))
                continue;
            var clone = PlanFeature.Create(version.Id, feature.FeatureKey, feature.DefaultEnabled, feature.Description);
            if (clone.IsFailure)
                return Result.Failure(clone.Error);
            version.AddFeature(clone.Value);
        }

        foreach (
            var module in modules
                .Select(m => m.Trim())
                .Where(m => m.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
        )
        {
            var key = EntitlementKey.Create($"module.{module}");
            if (key.IsFailure)
                return Result.Failure(key.Error);
            var feature = PlanFeature.Create(
                version.Id,
                key.Value,
                defaultEnabled: true,
                description: $"module.{module}"
            );
            if (feature.IsFailure)
                return Result.Failure(feature.Error);
            version.AddFeature(feature.Value);
        }

        var added = AddVersion(version, actorUserId, nowUtc);
        if (added.IsFailure || !publish)
            return added;

        return PublishVersion(version.Id, nowUtc, actorUserId, nowUtc);
    }

    /// <summary>
    /// Edición heredada: copia una edición ya superada (precios, límites, claves y features) y le suma módulos, para
    /// que las oficinas que la tienen ganen un módulo nuevo sin cambiar lo que pagan ni sus límites. Nace superada:
    /// nunca se vende ni reemplaza a la publicada.
    /// </summary>
    public Result<SubscriptionPlanVersion> AddLegacyEditionWithModules(
        Guid sourceVersionId,
        IReadOnlyCollection<string> extraModules,
        Guid actorUserId,
        DateTime nowUtc
    )
    {
        var source = FindVersionById(sourceVersionId);
        if (source is null)
            return Result.Failure<SubscriptionPlanVersion>(
                new Error("Plan.VersionNotFound", "Version does not exist on this plan.")
            );
        if (source.Status != PlanVersionStatus.Superseded)
            return Result.Failure<SubscriptionPlanVersion>(
                new Error(
                    "Plan.LegacyEditionSourceNotSuperseded",
                    "Only a superseded edition can be copied as a legacy edition."
                )
            );

        var draft = SubscriptionPlanVersion.Create(
            Id,
            _versions.Max(version => version.VersionNumber) + 1,
            source.TrialDaysDefault,
            source.SupportedBillingCycles.ToArray()
        );
        if (draft.IsFailure)
            return draft;
        var version = draft.Value;

        foreach (var entitlement in source.Entitlements)
        {
            var clone = PlanEntitlementDefinition.Create(
                version.Id,
                entitlement.Key,
                entitlement.ValueType,
                entitlement.DefaultValue,
                entitlement.Description
            );
            if (clone.IsFailure)
                return Result.Failure<SubscriptionPlanVersion>(clone.Error);
            version.AddEntitlementDefinition(clone.Value);
        }

        foreach (var tier in source.PriceTiers)
        {
            // UnitAmount es owned type: se clona el Money, no se reusa la instancia.
            var amount = Money.Create(tier.UnitAmount.Amount, tier.UnitAmount.Currency);
            if (amount.IsFailure)
                return Result.Failure<SubscriptionPlanVersion>(amount.Error);
            var clone = PlanPriceTier.Create(
                version.Id,
                tier.BillingCycle,
                tier.MinQuantity,
                tier.MaxQuantity,
                amount.Value
            );
            if (clone.IsFailure)
                return Result.Failure<SubscriptionPlanVersion>(clone.Error);
            version.AddPriceTier(clone.Value);
        }

        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var feature in source.Features)
        {
            var clone = PlanFeature.Create(version.Id, feature.FeatureKey, feature.DefaultEnabled, feature.Description);
            if (clone.IsFailure)
                return Result.Failure<SubscriptionPlanVersion>(clone.Error);
            version.AddFeature(clone.Value);
            keys.Add(feature.FeatureKey.Value);
        }

        foreach (
            var module in extraModules.Select(m => m.Trim().ToLowerInvariant()).Where(m => m.Length > 0).Distinct()
        )
        {
            var key = EntitlementKey.Create($"module.{module}");
            if (key.IsFailure)
                return Result.Failure<SubscriptionPlanVersion>(key.Error);
            if (!keys.Add(key.Value.Value))
                continue;
            var feature = PlanFeature.Create(
                version.Id,
                key.Value,
                defaultEnabled: true,
                description: $"module.{module}"
            );
            if (feature.IsFailure)
                return Result.Failure<SubscriptionPlanVersion>(feature.Error);
            version.AddFeature(feature.Value);
        }

        var added = AddVersion(version, actorUserId, nowUtc);
        if (added.IsFailure)
            return Result.Failure<SubscriptionPlanVersion>(added.Error);

        // Se valida como cualquier publicación y queda superada en el acto: solo la usan las oficinas re-ancladas.
        var published = version.Publish(nowUtc);
        if (published.IsFailure)
            return Result.Failure<SubscriptionPlanVersion>(published.Error);
        var superseded = version.Supersede(nowUtc);
        return superseded.IsFailure
            ? Result.Failure<SubscriptionPlanVersion>(superseded.Error)
            : Result.Success(version);
    }

    /// <summary>
    /// Publica una versión nueva idéntica a la actual pero con otro precio mensual/anual, superando
    /// la anterior. Como una versión publicada es inmutable, se versiona en vez de editar. Módulos,
    /// límites y demás features se conservan; los tramos por cantidad se clonan (PRICE-GAP-04). El precio
    /// nuevo aplica a las altas; los suscriptos siguen en su edición hasta una migración. El mismo precio no
    /// crea versión (devuelve <c>false</c>) y un plan retirado o archivado no cambia de precio.
    /// </summary>
    public Result<bool> RevisePrices(decimal monthlyUsd, decimal yearlyUsd, Guid actorUserId, DateTime nowUtc)
    {
        if (Status is PlanStatus.Deprecated or PlanStatus.Archived)
            return Result.Failure<bool>(
                new Error(
                    "Plan.PricesLocked",
                    $"A {Status.ToString().ToLowerInvariant()} plan cannot change its prices."
                )
            );

        var published = FindPublishedVersion();
        if (published is null)
            return Result.Failure<bool>(
                new Error("Plan.NoPublishedVersion", "Plan has no published version to revise.")
            );

        var monthly = Money.Create(monthlyUsd, "USD");
        if (monthly.IsFailure)
            return Result.Failure<bool>(monthly.Error);
        var yearly = Money.Create(yearlyUsd, "USD");
        if (yearly.IsFailure)
            return Result.Failure<bool>(yearly.Error);
        var revisedTiers = RevisedTiers(monthly.Value, yearly.Value);
        if (revisedTiers.IsFailure)
            return Result.Failure<bool>(revisedTiers.Error);
        if (PriceTierRevision.SameTerms(TierTermsOf(published), revisedTiers.Value))
            return Result.Success(false);

        var revised = PublishRevisedPrices(published, revisedTiers.Value, actorUserId, nowUtc);
        return revised.IsFailure ? Result.Failure<bool>(revised.Error) : Result.Success(true);
    }

    /// <summary>Los tramos que tendría la edición nueva con estos precios, sin cambiar nada (vista previa).</summary>
    public Result<IReadOnlyList<PriceTierTerms>> RevisedTiers(Money monthly, Money yearly)
    {
        var published = FindPublishedVersion();
        return published is null
            ? Result.Failure<IReadOnlyList<PriceTierTerms>>(
                new Error("Plan.NoPublishedVersion", "Plan has no published version to revise.")
            )
            : PriceTierRevision.Revise(TierTermsOf(published), published.SupportedBillingCycles, monthly, yearly);
    }

    private Result PublishRevisedPrices(
        SubscriptionPlanVersion published,
        IReadOnlyList<PriceTierTerms> tierTerms,
        Guid actorUserId,
        DateTime nowUtc
    )
    {
        var draft = SubscriptionPlanVersion.Create(
            Id,
            NextVersionNumber(),
            published.TrialDaysDefault,
            published.SupportedBillingCycles.ToArray()
        );
        if (draft.IsFailure)
            return Result.Failure(draft.Error);

        var version = draft.Value;

        foreach (var entitlement in published.Entitlements)
        {
            var clone = PlanEntitlementDefinition.Create(
                version.Id,
                entitlement.Key,
                entitlement.ValueType,
                entitlement.DefaultValue,
                entitlement.Description
            );
            if (clone.IsFailure)
                return Result.Failure(clone.Error);
            version.AddEntitlementDefinition(clone.Value);
        }

        foreach (var feature in published.Features)
        {
            var clone = PlanFeature.Create(version.Id, feature.FeatureKey, feature.DefaultEnabled, feature.Description);
            if (clone.IsFailure)
                return Result.Failure(clone.Error);
            version.AddFeature(clone.Value);
        }

        foreach (var terms in tierTerms)
        {
            // Copia propia: Money es owned type y EF no comparte una instancia entre filas.
            var tier = PlanPriceTier.Create(
                version.Id,
                terms.Cycle,
                terms.MinQuantity,
                terms.MaxQuantity,
                Money.Create(terms.UnitAmount.Amount, terms.UnitAmount.Currency).Value
            );
            if (tier.IsFailure)
                return Result.Failure(tier.Error);
            version.AddPriceTier(tier.Value);
        }

        var added = AddVersion(version, actorUserId, nowUtc);
        if (added.IsFailure)
            return added;

        return PublishVersion(version.Id, nowUtc, actorUserId, nowUtc);
    }

    /// <summary>
    /// Publica una versión nueva idéntica a la actual más las claves de <paramref name="seeds"/> que
    /// todavía no define, superando la anterior. Las claves ya presentes nunca se modifican (su valor
    /// es contrato comercial vigente). Si no falta ninguna, no crea versión. Devuelve cuántas agregó.
    /// </summary>
    /// <param name="publish">false: deja la edición nueva en borrador (V2-F6-L12); si ya hay uno, no abre otro y devuelve 0.</param>
    public Result<int> AddMissingEntitlements(
        IReadOnlyCollection<EntitlementSeed> seeds,
        Guid actorUserId,
        DateTime nowUtc,
        bool publish = true
    )
    {
        var published = FindPublishedVersion();
        if (published is null)
            return Result.Failure<int>(
                new Error("Plan.NoPublishedVersion", "Plan has no published version to revise.")
            );

        var present = published.Entitlements.Select(e => e.Key.Value).ToHashSet(StringComparer.Ordinal);
        var missing = seeds.Where(seed => !present.Contains(seed.Key)).ToArray();
        if (missing.Length == 0 || (!publish && HasDraftEdition))
            return Result.Success(0);

        var draft = SubscriptionPlanVersion.Create(
            Id,
            NextVersionNumber(),
            published.TrialDaysDefault,
            published.SupportedBillingCycles.ToArray()
        );
        if (draft.IsFailure)
            return Result.Failure<int>(draft.Error);

        var version = draft.Value;

        foreach (var entitlement in published.Entitlements)
        {
            var clone = PlanEntitlementDefinition.Create(
                version.Id,
                entitlement.Key,
                entitlement.ValueType,
                entitlement.DefaultValue,
                entitlement.Description
            );
            if (clone.IsFailure)
                return Result.Failure<int>(clone.Error);
            version.AddEntitlementDefinition(clone.Value);
        }

        foreach (var seed in missing)
        {
            var key = EntitlementKey.Create(seed.Key);
            if (key.IsFailure)
                return Result.Failure<int>(key.Error);
            var definition = PlanEntitlementDefinition.Create(
                version.Id,
                key.Value,
                seed.ValueType,
                seed.DefaultValue,
                description: seed.Key
            );
            if (definition.IsFailure)
                return Result.Failure<int>(definition.Error);
            version.AddEntitlementDefinition(definition.Value);
        }

        foreach (var tier in published.PriceTiers)
        {
            // UnitAmount es owned type: hay que clonar el Money, no reusar la instancia del tier viejo.
            var amount = Money.Create(tier.UnitAmount.Amount, tier.UnitAmount.Currency);
            if (amount.IsFailure)
                return Result.Failure<int>(amount.Error);
            var clone = PlanPriceTier.Create(
                version.Id,
                tier.BillingCycle,
                tier.MinQuantity,
                tier.MaxQuantity,
                amount.Value
            );
            if (clone.IsFailure)
                return Result.Failure<int>(clone.Error);
            version.AddPriceTier(clone.Value);
        }

        foreach (var feature in published.Features)
        {
            var clone = PlanFeature.Create(version.Id, feature.FeatureKey, feature.DefaultEnabled, feature.Description);
            if (clone.IsFailure)
                return Result.Failure<int>(clone.Error);
            version.AddFeature(clone.Value);
        }

        var added = AddVersion(version, actorUserId, nowUtc);
        if (added.IsFailure)
            return Result.Failure<int>(added.Error);
        if (!publish)
            return Result.Success(missing.Length);

        var publishResult = PublishVersion(version.Id, nowUtc, actorUserId, nowUtc);
        if (publishResult.IsFailure)
            return Result.Failure<int>(publishResult.Error);

        return Result.Success(missing.Length);
    }

    /// <summary>
    /// Publica una edición nueva igual a la vigente con estas claves de plataforma en su valor (agrega las que falten y
    /// corrige las que difieran). Idempotente: si la publicada ya las tiene así, no crea nada y devuelve <c>false</c>.
    /// Quien ya es cliente sigue en su edición contratada.
    /// </summary>
    public Result<bool> RevisePlatformEntitlements(
        IReadOnlyCollection<EntitlementSeed> targets,
        Guid actorUserId,
        DateTime nowUtc
    )
    {
        var published = FindPublishedVersion();
        if (published is null)
            return Result.Failure<bool>(
                new Error("Plan.NoPublishedVersion", "Plan has no published version to revise.")
            );

        if (Defines(published, targets))
            return Result.Success(false);

        var draft = OpenDraft(published.TrialDaysDefault, [], actorUserId, nowUtc);
        if (draft.IsFailure)
            return Result.Failure<bool>(draft.Error);

        var replaced = draft.Value.ReplacePlatformEntitlements(targets);
        if (replaced.IsFailure)
            return Result.Failure<bool>(replaced.Error);

        var publishResult = PublishVersion(draft.Value.Id, nowUtc, actorUserId, nowUtc);
        return publishResult.IsFailure ? Result.Failure<bool>(publishResult.Error) : Result.Success(true);
    }

    /// <summary>La edición vigente la publicó un operador (V2-F6-L12): el sistema no la reemplaza por su cuenta.</summary>
    public bool PublishedByOperator => FindPublishedVersion() is { } published && published.PublishedBy != Guid.Empty;

    /// <summary>Hay una edición en borrador esperando publicarse.</summary>
    public bool HasDraftEdition => _versions.Exists(version => version.Status == PlanVersionStatus.Draft);

    /// <summary>El borrador pendiente que ya define estas claves con estos valores; null si no hay.</summary>
    public SubscriptionPlanVersion? FindDraftEditionDefining(IReadOnlyCollection<EntitlementSeed> targets)
    {
        foreach (var version in _versions)
            if (version.Status == PlanVersionStatus.Draft && Defines(version, targets))
                return version;
        return null;
    }

    /// <summary>La edición publicada ya define estas claves con estos valores.</summary>
    public bool PublishedEditionDefines(IReadOnlyCollection<EntitlementSeed> targets) =>
        FindPublishedVersion() is { } published && Defines(published, targets);

    /// <summary>
    /// Deja lista, sin publicarla, una edición igual a la publicada con estas claves en su valor (F8). Publicarla es un
    /// paso aparte (<see cref="PublishVersion"/>). No abre un segundo borrador.
    /// </summary>
    public Result<SubscriptionPlanVersion> PrepareDraftEdition(
        IReadOnlyCollection<EntitlementSeed> targets,
        Guid actorUserId,
        DateTime nowUtc
    )
    {
        var published = FindPublishedVersion();
        if (published is null)
            return Result.Failure<SubscriptionPlanVersion>(
                new Error("Plan.NoPublishedVersion", "Plan has no published version to revise.")
            );
        if (HasDraftEdition)
            return Result.Failure<SubscriptionPlanVersion>(
                new Error("Plan.DraftAlreadyExists", "Plan already has a draft edition.")
            );

        var draft = OpenDraft(published.TrialDaysDefault, [], actorUserId, nowUtc);
        if (draft.IsFailure)
            return draft;

        var replaced = draft.Value.ReplacePlatformEntitlements(targets);
        return replaced.IsFailure ? Result.Failure<SubscriptionPlanVersion>(replaced.Error) : draft;
    }

    /// <summary>
    /// Publica una edición nueva con otros términos comerciales (precio por ciclo, asientos, almacenamiento,
    /// invitaciones) y todo lo demás copiado de la publicada: módulos, claves de plataforma y días de trial (D10).
    /// Idempotente: si la publicada ya tiene esos términos, no crea nada y devuelve <c>false</c>. Quien ya es
    /// cliente sigue en su edición contratada (D4).
    /// </summary>
    public Result<bool> ReviseCommercialTerms(CommercialTerms target, Guid actorUserId, DateTime nowUtc)
    {
        var published = FindPublishedVersion();
        if (published is null)
            return Result.Failure<bool>(
                new Error("Plan.NoPublishedVersion", "Plan has no published version to revise.")
            );

        // V2-F6-L12: un cambio del sistema no pisa el precio que publicó un operador; aplica el resto.
        if (actorUserId == Guid.Empty && published.PublishedBy != Guid.Empty)
            target = target.WithPricesFrom(CommercialTerms.Of(published));

        if (CommercialTerms.Of(published) == target)
            return Result.Success(false);

        if (target.Prices.Count == 0)
            return Result.Failure<bool>(
                new Error("Plan.TermsWithoutPrice", "Commercial terms need at least one price.")
            );

        var draft = SubscriptionPlanVersion.Create(
            Id,
            NextVersionNumber(),
            published.TrialDaysDefault,
            target.Prices.Keys.Order().ToArray()
        );
        if (draft.IsFailure)
            return Result.Failure<bool>(draft.Error);

        var version = draft.Value;
        var commercial = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            [CommercialTerms.SeatsMaxKey] = target.SeatsMax?.ToString(CultureInfo.InvariantCulture),
            [CommercialTerms.StorageMaxBytesKey] = target.StorageMaxBytes?.ToString(CultureInfo.InvariantCulture),
            [CommercialTerms.InvitationsMaxPendingKey] = target.InvitationsMaxPending?.ToString(
                CultureInfo.InvariantCulture
            ),
        };

        foreach (var entitlement in published.Entitlements)
        {
            var value =
                commercial.TryGetValue(entitlement.Key.Value, out var revised) && revised is not null
                    ? revised
                    : entitlement.DefaultValue;
            var clone = PlanEntitlementDefinition.Create(
                version.Id,
                entitlement.Key,
                entitlement.ValueType,
                value,
                entitlement.Description
            );
            if (clone.IsFailure)
                return Result.Failure<bool>(clone.Error);
            version.AddEntitlementDefinition(clone.Value);
        }

        var present = published.Entitlements.Select(e => e.Key.Value).ToHashSet(StringComparer.Ordinal);
        foreach (var (key, value) in commercial.Where(pair => pair.Value is not null && !present.Contains(pair.Key)))
        {
            var definition = PlanEntitlementDefinition.Create(
                version.Id,
                EntitlementKey.Create(key).Value,
                CommercialTerms.TypeOf(key),
                value!,
                key
            );
            if (definition.IsFailure)
                return Result.Failure<bool>(definition.Error);
            version.AddEntitlementDefinition(definition.Value);
        }

        foreach (var feature in published.Features)
        {
            var clone = PlanFeature.Create(version.Id, feature.FeatureKey, feature.DefaultEnabled, feature.Description);
            if (clone.IsFailure)
                return Result.Failure<bool>(clone.Error);
            version.AddFeature(clone.Value);
        }

        foreach (var (cycle, price) in target.Prices)
        {
            // Money es owned type: una instancia nueva por tramo.
            var amount = Money.Create(price.Amount, price.Currency);
            if (amount.IsFailure)
                return Result.Failure<bool>(amount.Error);
            var tier = PlanPriceTier.Create(version.Id, cycle, minQuantity: 1, maxQuantity: null, amount.Value);
            if (tier.IsFailure)
                return Result.Failure<bool>(tier.Error);
            version.AddPriceTier(tier.Value);
        }

        var added = AddVersion(version, actorUserId, nowUtc);
        if (added.IsFailure)
            return Result.Failure<bool>(added.Error);

        var publishResult = PublishVersion(version.Id, nowUtc, actorUserId, nowUtc);
        return publishResult.IsFailure ? Result.Failure<bool>(publishResult.Error) : Result.Success(true);
    }

    private static bool Defines(SubscriptionPlanVersion version, IReadOnlyCollection<EntitlementSeed> targets)
    {
        foreach (var seed in targets)
        {
            var found = false;
            foreach (var entitlement in version.Entitlements)
                found |= entitlement.Key.Value == seed.Key && entitlement.DefaultValue == seed.DefaultValue;
            if (!found)
                return false;
        }

        return true;
    }

    private static IReadOnlyList<PriceTierTerms> TierTermsOf(SubscriptionPlanVersion version)
    {
        var terms = new List<PriceTierTerms>(version.PriceTiers.Count);
        foreach (var tier in version.PriceTiers)
            terms.Add(new PriceTierTerms(tier.BillingCycle, tier.MinQuantity, tier.MaxQuantity, tier.UnitAmount));
        return terms;
    }

    public SubscriptionPlanVersion? GetPublishedVersion() => FindPublishedVersion();

    private SubscriptionPlanVersion? FindVersionById(Guid versionId)
    {
        foreach (var version in _versions)
        {
            if (version.Id == versionId)
                return version;
        }

        return null;
    }

    private SubscriptionPlanVersion? FindPublishedVersion()
    {
        foreach (var version in _versions)
        {
            if (version.Status == PlanVersionStatus.Published)
                return version;
        }

        return null;
    }

    private void Touch(Guid actorUserId, DateTime nowUtc)
    {
        UpdatedAtUtc = nowUtc;
        UpdatedBy = actorUserId;
    }
}
