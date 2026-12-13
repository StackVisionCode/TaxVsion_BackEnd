using TaxVision.Subscription.Application.Catalog.Revisions;
using TaxVision.Subscription.Domain.Migrations;
using TaxVision.Subscription.Domain.Plans;
using TaxVision.Subscription.Tests.TestDoubles;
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
    public async Task Starter_gets_an_edition_without_the_portal_and_pro_keeps_its_own()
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
        Assert.Equal(proEdition, pro.GetPublishedVersion()!.Id);
    }

    // PW-03 (D-20): quitar una función a oficinas que ya existen no entra hoy; entra con 30 días de aviso.
    [Fact]
    public async Task Removing_the_portal_does_not_move_current_offices_before_the_notice()
    {
        var starter = Plan("starter", onSale: true);
        var before = starter.GetPublishedVersion()!;
        var office = ActiveOn(starter);
        var migrations = new InMemorySubscriberMigrationRepo();

        var result = await ApplyAsync(
            new StarterWithoutClientPortalRevision(),
            [starter],
            [office],
            migrations: migrations
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        Assert.Equal(before.Id, office.PlanVersionId);
        var notice = Assert.Single(migrations.Migrations);
        Assert.Equal(SubscriberMigrationMode.AtNextRenewal, notice.Mode);
        Assert.Equal(30, notice.NoticeDays);
        Assert.Equal(starter.GetPublishedVersion()!.Id, notice.ToVersionId);
        Assert.Equal([office.TenantId], notice.PendingTenantIds());
        Assert.Contains("notice 1", result.Value);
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
