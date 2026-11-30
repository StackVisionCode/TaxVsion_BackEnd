using TaxVision.Subscription.Application.Catalog.Revisions;
using static TaxVision.Subscription.Tests.TestDoubles.CommercialCatalogFixture;

namespace TaxVision.Subscription.Tests.Application;

/// <summary>
/// Decisión del dueño (2026-11-30): Enterprise incluye documentos con IA ilimitados. Solo suma, así que quien ya
/// está en la edición vigente pasa a la nueva.
/// </summary>
public sealed class EnterpriseAiDocumentsRevisionTests
{
    private const string Key = "financial.documents_per_month";

    [Fact]
    public async Task Enterprise_gets_unlimited_ai_documents_and_its_offices_move_to_the_new_edition()
    {
        var enterprise = Plan("enterprise", onSale: true);
        var before = enterprise.GetPublishedVersion()!;
        var office = ActiveOn(enterprise);

        var result = await ApplyAsync(new EnterpriseAiDocumentsRevision(), [enterprise], [office]);

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        var published = enterprise.GetPublishedVersion()!;
        Assert.NotEqual(before.Id, published.Id);
        Assert.Equal("unlimited", Value(published, Key));
        Assert.Equal(published.Id, office.PlanVersionId);
        Assert.True(enterprise.IsOnSale);
    }

    [Fact]
    public async Task Running_it_again_changes_nothing()
    {
        var enterprise = Plan("enterprise", onSale: true);
        await ApplyAsync(new EnterpriseAiDocumentsRevision(), [enterprise]);
        var editions = enterprise.Versions.Count;

        var result = await ApplyAsync(new EnterpriseAiDocumentsRevision(), [enterprise]);

        Assert.Contains("already current", result.Value);
        Assert.Equal(editions, enterprise.Versions.Count);
    }
}
