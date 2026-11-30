using TaxVision.Subscription.Application.Catalog.Revisions;
using TaxVision.Subscription.Domain.Entitlements;
using TaxVision.Subscription.Domain.ValueObjects;
using TaxVision.Subscription.Tests.TestDoubles;
using static TaxVision.Subscription.Tests.TestDoubles.CommercialCatalogFixture;

namespace TaxVision.Subscription.Tests.Application;

/// <summary>
/// Decisión del dueño (2026-11-30): las oficinas Enterprise que siguen en una edición anterior reciben ya los documentos
/// con IA ilimitados como excepción, sin tocar su almacenamiento ni sus términos.
/// </summary>
public sealed class EnterpriseAiDocumentsForCurrentOfficesRevisionTests
{
    private const string Key = "financial.documents_per_month";

    [Fact]
    public async Task Offices_on_an_older_enterprise_edition_get_unlimited_ai_documents_as_an_override()
    {
        var enterprise = Plan("enterprise", onSale: true);
        var older = enterprise.GetPublishedVersion()!;
        await ApplyAsync(new EnterpriseAiDocumentsRevision(), [enterprise]);
        var behind = ActiveOn(enterprise, older);
        var current = ActiveOn(enterprise);
        var pro = Plan("pro");
        var proOffice = ActiveOn(pro);
        var overrides = new FakeEntitlementOverrideRepo();

        var result = await ApplyAsync(
            new EnterpriseAiDocumentsForCurrentOfficesRevision(),
            [enterprise, pro],
            [behind, current, proOffice],
            overrides: overrides
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        var granted = Assert.Single(overrides.Items);
        Assert.Equal(behind.TenantId, granted.TenantId);
        Assert.Equal(Key, granted.Key);
        Assert.Equal("unlimited", granted.Value);
        Assert.Null(granted.ExpiresAtUtc);
        Assert.Equal(older.Id, behind.PlanVersionId);
    }

    [Fact]
    public async Task An_existing_override_is_left_alone_and_a_second_run_adds_nothing()
    {
        var enterprise = Plan("enterprise", onSale: true);
        var older = enterprise.GetPublishedVersion()!;
        await ApplyAsync(new EnterpriseAiDocumentsRevision(), [enterprise]);
        var custom = ActiveOn(enterprise, older);
        var plain = ActiveOn(enterprise, older);
        var deal = TenantEntitlementOverride
            .Grant(
                custom.TenantId,
                EntitlementKey.Create(Key).Value,
                EntitlementValueType.Int,
                "5000",
                "Deal",
                null,
                Guid.NewGuid(),
                DateTime.UtcNow
            )
            .Value;
        var overrides = new FakeEntitlementOverrideRepo(deal);

        await ApplyAsync(
            new EnterpriseAiDocumentsForCurrentOfficesRevision(),
            [enterprise],
            [custom, plain],
            overrides: overrides
        );
        await ApplyAsync(
            new EnterpriseAiDocumentsForCurrentOfficesRevision(),
            [enterprise],
            [custom, plain],
            overrides: overrides
        );

        Assert.Equal(2, overrides.Items.Count);
        Assert.Equal("5000", overrides.Items.Single(item => item.TenantId == custom.TenantId).Value);
        Assert.Equal("unlimited", overrides.Items.Single(item => item.TenantId == plain.TenantId).Value);
    }

    // Una excepción que dejó un despliegue anterior (1 000) pasa a ilimitado.
    [Fact]
    public async Task An_override_left_by_an_earlier_deploy_becomes_unlimited()
    {
        var enterprise = Plan("enterprise", onSale: true);
        var older = enterprise.GetPublishedVersion()!;
        await ApplyAsync(new EnterpriseAiDocumentsRevision(), [enterprise]);
        var office = ActiveOn(enterprise, older);
        var earlier = TenantEntitlementOverride
            .Grant(
                office.TenantId,
                EntitlementKey.Create(Key).Value,
                EntitlementValueType.Int,
                "1000",
                "Earlier deploy",
                null,
                CatalogRevisionContext.DeployActor,
                DateTime.UtcNow
            )
            .Value;
        var overrides = new FakeEntitlementOverrideRepo(earlier);

        await ApplyAsync(
            new EnterpriseAiDocumentsForCurrentOfficesRevision(),
            [enterprise],
            [office],
            overrides: overrides
        );

        Assert.Equal("unlimited", Assert.Single(overrides.Items).Value);
    }
}
