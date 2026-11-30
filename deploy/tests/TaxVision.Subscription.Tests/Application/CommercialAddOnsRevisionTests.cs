using TaxVision.Subscription.Application.Catalog.Revisions;
using TaxVision.Subscription.Domain.AddOns;
using TaxVision.Subscription.Domain.Entitlements;
using TaxVision.Subscription.Domain.ValueObjects;
using TaxVision.Subscription.Tests.TestDoubles;
using static TaxVision.Subscription.Tests.TestDoubles.CommercialCatalogFixture;

namespace TaxVision.Subscription.Tests.Application;

/// <summary>
/// F8 (COM-F8-PUB): los add-ons nuevos con precio aprobado (COM-014) quedan publicados al desplegar; un borrador de una
/// corrida anterior se publica; uno que ya existe publicado o retirado no se toca; y el add-on de Mileage concede también
/// la app del cliente (APP-005).
/// </summary>
public sealed class CommercialAddOnsRevisionTests
{
    [Fact]
    public async Task New_addons_are_published_with_the_approved_prices()
    {
        var addOns = new FakeAddOnDefinitionRepository();

        var result = await ApplyAsync(new CommercialAddOnsRevision(), [], addOns: addOns);

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        Assert.Equal(CommercialAddOnCatalog.FirstRelease.Count, (await addOns.GetPublishedAsync()).Count);
        var expected = new Dictionary<string, (decimal, decimal)>
        {
            ["addon.external_drive"] = (9m, 90m),
            ["addon.access.client_mobile"] = (15m, 150m),
            ["addon.access.crm_mobile"] = (15m, 150m),
            ["addon.access.mobile_bundle"] = (25m, 250m),
            ["addon.signature.requests"] = (10m, 100m),
            ["addon.communication.recording"] = (8m, 80m),
            ["addon.communication.transcript"] = (10m, 100m),
            ["addon.email.mailbox"] = (5m, 50m),
            ["addon.financial.documents"] = (9m, 90m),
        };
        foreach (var (code, (monthly, yearly)) in expected)
        {
            var definition = (await addOns.GetByCodeAsync(code))!;
            Assert.Equal(AddOnDefinitionStatus.Published, definition.Status);
            // Publicar fija la primera edición de precio.
            Assert.Equal(1, definition.PriceVersion);
            Assert.Equal(monthly, definition.ResolveUnitPrice(BillingCycle.Monthly, 1).Value.Amount);
            Assert.Equal(yearly, definition.ResolveUnitPrice(BillingCycle.Yearly, 1).Value.Amount);
            // Recibo PDF: nombre comercial en inglés y en español.
            Assert.False(string.IsNullOrWhiteSpace(definition.Name));
            Assert.False(string.IsNullOrWhiteSpace(definition.Labels!.EsName));
        }
    }

    [Fact]
    public async Task A_draft_left_by_an_earlier_run_is_published_and_audited()
    {
        var draft = CommercialAddOnCatalog
            .All.Single(item => item.Code == "addon.email.mailbox")
            .BuildDraft(DateTime.UtcNow)
            .Value;
        var addOns = new FakeAddOnDefinitionRepository(draft);
        var audit = new InMemoryCatalogAuditLog();

        var result = await ApplyAsync(new CommercialAddOnsRevision(), [], addOns: addOns, audit: audit);

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        Assert.Same(draft, await addOns.GetByCodeAsync("addon.email.mailbox"));
        Assert.Equal(AddOnDefinitionStatus.Published, draft.Status);
        Assert.Contains(audit.Entries, entry => entry.Action == "addon.published" && entry.EntityId == draft.Id);
        Assert.Contains($"published {CommercialAddOnCatalog.FirstRelease.Count}", result.Value);
    }

    [Fact]
    public async Task A_withdrawn_addon_stays_withdrawn()
    {
        var withdrawn = Published("addon.external_drive");
        withdrawn.Deprecate(Guid.Empty, DateTime.UtcNow);
        var addOns = new FakeAddOnDefinitionRepository(withdrawn);

        await ApplyAsync(new CommercialAddOnsRevision(), [], addOns: addOns);

        Assert.Equal(AddOnDefinitionStatus.Deprecated, withdrawn.Status);
    }

    [Fact]
    public async Task The_mobile_bundle_excludes_the_single_apps_and_quota_packs_stack()
    {
        var addOns = new FakeAddOnDefinitionRepository();

        await ApplyAsync(new CommercialAddOnsRevision(), [], addOns: addOns);

        var bundle = (await addOns.GetByCodeAsync("addon.access.mobile_bundle"))!;
        Assert.Equal(
            ["access.client_mobile", "access.crm_mobile"],
            bundle.Entitlements.Select(e => e.Key.Value).Order()
        );
        Assert.All(bundle.Entitlements, e => Assert.Equal(AddOnMergeStrategy.Or, e.MergeStrategy));
        foreach (
            var code in new[] { "addon.access.client_mobile", "addon.access.crm_mobile", "addon.access.mobile_bundle" }
        )
            Assert.Equal("mobile_access", (await addOns.GetByCodeAsync(code))!.MutexGroup);
        var signatures = (await addOns.GetByCodeAsync("addon.signature.requests"))!;
        Assert.True(signatures.AllowMultipleInstances);
        Assert.Equal(
            ("50", AddOnMergeStrategy.Sum),
            (signatures.Entitlements.Single().Value, signatures.Entitlements.Single().MergeStrategy)
        );
    }

    [Fact]
    public async Task An_existing_code_is_not_touched_and_a_rerun_creates_nothing()
    {
        var existing = Published("addon.external_drive");
        existing.RevisePrices(
            Money.Create(12m, "USD").Value,
            Money.Create(120m, "USD").Value,
            "edited",
            Guid.Empty,
            DateTime.UtcNow
        );
        var addOns = new FakeAddOnDefinitionRepository(existing);

        await ApplyAsync(new CommercialAddOnsRevision(), [], addOns: addOns);
        var again = await ApplyAsync(new CommercialAddOnsRevision(), [], addOns: addOns);

        Assert.True(again.IsSuccess);
        var kept = (await addOns.GetByCodeAsync("addon.external_drive"))!;
        Assert.Same(existing, kept);
        Assert.Equal(12m, kept.ResolveUnitPrice(BillingCycle.Monthly, 1).Value.Amount);
        Assert.Contains("created 0", again.Value);
        Assert.Contains("published 0", again.Value);
    }

    [Fact]
    public async Task Mileage_grants_the_client_app_as_well()
    {
        var mileage = ModuleShadow("mileage");
        var addOns = new FakeAddOnDefinitionRepository(mileage);

        await ApplyAsync(new CommercialAddOnsRevision(), [], addOns: addOns);

        var grant = Assert.Single(mileage.Entitlements);
        Assert.Equal(
            ("access.client_mobile", "True", AddOnMergeStrategy.Or),
            (grant.Key.Value, grant.Value, grant.MergeStrategy)
        );
        Assert.Equal(AddOnDefinitionStatus.Published, mileage.Status);
        // El módulo sigue concedido por su feature.
        Assert.Contains(mileage.Features, f => f.FeatureKey.Value == "module.mileage");
    }

    [Fact]
    public async Task Without_the_addon_catalog_the_revision_fails_closed()
    {
        var result = await ApplyAsync(new CommercialAddOnsRevision(), [], addOns: null);

        Assert.True(result.IsFailure);
        Assert.Equal("CatalogRevision.AddOnsUnavailable", result.Error.Code);
    }

    [Fact]
    public void Every_grant_names_a_registry_key_whose_rule_matches()
    {
        foreach (var addOn in CommercialAddOnCatalog.All)
        foreach (var grant in addOn.Grants)
        {
            var descriptor = BuildingBlocks.Entitlements.EntitlementKeyRegistry.Find(grant.Key)!;
            Assert.Equal(descriptor.AddOnRule.ToString(), grant.MergeStrategy.ToString());
            Assert.Equal(
                grant.MergeStrategy == AddOnMergeStrategy.Or ? EntitlementValueType.Bool : EntitlementValueType.Int,
                grant.ValueType
            );
        }
    }
}
