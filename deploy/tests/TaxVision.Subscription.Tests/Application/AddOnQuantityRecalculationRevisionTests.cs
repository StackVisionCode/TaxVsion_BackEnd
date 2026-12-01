using TaxVision.Subscription.Application.Catalog.Revisions;
using TaxVision.Subscription.Domain.AddOns;
using TaxVision.Subscription.Tests.TestDoubles;
using static TaxVision.Subscription.Tests.TestDoubles.CommercialCatalogFixture;

namespace TaxVision.Subscription.Tests.Application;

/// <summary>
/// D6: al desplegar el arreglo de la cantidad, una revisión vacía del catálogo dispara el recálculo de todas las
/// oficinas (su aviso), así quien compró varias unidades recibe ya lo que pagó. No cambia el catálogo.
/// </summary>
public sealed class AddOnQuantityRecalculationRevisionTests
{
    [Fact]
    public void It_runs_once_at_deploy_after_the_earlier_revisions()
    {
        var all = CatalogRevisionCatalog.All;

        Assert.Single(all, revision => revision is AddOnQuantityRecalculationRevision);
        Assert.True(
            all.ToList().FindIndex(revision => revision is AddOnQuantityRecalculationRevision)
                > all.ToList().FindIndex(revision => revision is ClientPortalAddOnRevision)
        );
        Assert.Equal(all.Count, all.Select(revision => revision.Id).Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public async Task It_changes_no_plan_nor_add_on_and_leaves_the_recalculation_to_its_follow_up()
    {
        var plan = Plan("enterprise", onSale: true);
        var addOns = new FakeAddOnDefinitionRepository(Published(CommercialAddOnCatalog.AiDocuments));
        var audit = new InMemoryCatalogAuditLog();

        var result = await ApplyAsync(new AddOnQuantityRecalculationRevision(), [plan], addOns: addOns, audit: audit);

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        Assert.Contains("recalculate", result.Value, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(audit.Entries);
    }
}
