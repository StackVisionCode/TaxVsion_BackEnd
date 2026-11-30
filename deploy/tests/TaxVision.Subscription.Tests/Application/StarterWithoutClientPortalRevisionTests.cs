using TaxVision.Subscription.Application.Catalog.Revisions;
using TaxVision.Subscription.Domain.Plans;
using static TaxVision.Subscription.Tests.TestDoubles.CommercialCatalogFixture;

namespace TaxVision.Subscription.Tests.Application;

/// <summary>
/// Decisión del dueño (2026-11-30): Starter no trae el portal web del cliente; Pro sí. La oficina de la edición vigente
/// de Starter pasa a la nueva (mismos términos, solo sin portal).
/// </summary>
public sealed class StarterWithoutClientPortalRevisionTests
{
    private const string Key = "access.client_portal";

    [Fact]
    public void The_matrix_gives_the_portal_to_pro_but_not_to_starter()
    {
        Assert.Equal("False", CommercialEditionMatrix.Starter.Single(seed => seed.Key == Key).DefaultValue);
        Assert.Equal("True", CommercialEditionMatrix.Pro.Single(seed => seed.Key == Key).DefaultValue);
    }

    [Fact]
    public async Task Starter_gets_an_edition_without_the_portal_and_its_offices_move_to_it()
    {
        var starter = Plan("starter", onSale: true);
        var pro = Plan("pro", onSale: true);
        var before = starter.GetPublishedVersion()!;
        var proEdition = pro.GetPublishedVersion()!.Id;
        var office = ActiveOn(starter);

        var result = await ApplyAsync(new StarterWithoutClientPortalRevision(), [starter, pro], [office]);

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        var published = starter.GetPublishedVersion()!;
        Assert.NotEqual(before.Id, published.Id);
        Assert.Equal("False", Value(published, Key));
        Assert.Equal(published.Id, office.PlanVersionId);
        Assert.Equal(proEdition, pro.GetPublishedVersion()!.Id);
    }

    [Fact]
    public async Task Running_it_again_changes_nothing()
    {
        var starter = Plan("starter", onSale: true);
        await ApplyAsync(new StarterWithoutClientPortalRevision(), [starter]);
        var editions = starter.Versions.Count;

        var result = await ApplyAsync(new StarterWithoutClientPortalRevision(), [starter]);

        Assert.Contains("already current", result.Value);
        Assert.Equal(editions, starter.Versions.Count);
    }
}
