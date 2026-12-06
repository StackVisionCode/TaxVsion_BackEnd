using System.Reflection;
using TaxVision.Subscription.Application.AddOns.Queries;
using TaxVision.Subscription.Domain.AddOns;
using TaxVision.Subscription.Domain.Plans;
using TaxVision.Subscription.Tests.TestDoubles;
using static TaxVision.Subscription.Tests.TestDoubles.CommercialCatalogFixture;

namespace TaxVision.Subscription.Tests.Application;

/// <summary>
/// F10 (COM-017): el landing lee los add-ons públicos de la API. Solo sale lo que se puede comprar sobre algún plan a la
/// venta, con su precio, sus textos en/es y lo que concede; nunca un borrador, uno retirado ni un dato de oficinas.
/// </summary>
public sealed class PublicAddOnsVisibilityTests
{
    [Fact]
    public async Task Only_published_priced_addons_purchasable_on_a_plan_on_sale_are_listed()
    {
        var pro = EditionWith("pro", CommercialEditionMatrix.Pro, onSale: true);
        var hidden = EditionWith("starter", CommercialEditionMatrix.Starter, onSale: false);
        var drive = Published(CommercialAddOnCatalog.ExternalDrive);
        var mailbox = Published(CommercialAddOnCatalog.Mailbox);
        var draft = CommercialAddOnCatalog
            .All.Single(a => a.Code == CommercialAddOnCatalog.CrmMobile)
            .BuildDraft(DateTime.UtcNow)
            .Value;
        var withdrawn = Published(CommercialAddOnCatalog.Recording);
        withdrawn.Deprecate(Guid.Empty, DateTime.UtcNow);

        var listed = await HandleAsync([pro, hidden], drive, mailbox, draft, withdrawn);

        var publicDrive = Assert.Single(listed, a => a.Code == CommercialAddOnCatalog.ExternalDrive);
        Assert.Equal(["pro"], publicDrive.PurchasableOn);
        Assert.Equal("Nube externa", publicDrive.Labels.Es.Name);
        Assert.Equal(9m, publicDrive.MonthlyUsd);
        Assert.DoesNotContain(listed, a => a.Code == CommercialAddOnCatalog.CrmMobile);
        Assert.DoesNotContain(listed, a => a.Code == CommercialAddOnCatalog.Recording);
        // Pro no tiene el módulo de correo en este escenario: el buzón no se puede comprar en ningún plan a la venta.
        Assert.DoesNotContain(listed, a => a.Code == CommercialAddOnCatalog.Mailbox);
    }

    [Fact]
    public async Task An_addon_every_plan_on_sale_includes_is_shown_as_included_not_for_sale()
    {
        var enterprise = EditionWith("enterprise", CommercialEditionMatrix.Enterprise, onSale: true);

        var listed = await HandleAsync([enterprise], Published(CommercialAddOnCatalog.ExternalDrive));

        Assert.Empty(listed);
    }

    [Fact]
    public async Task Module_addons_come_with_the_module_labels()
    {
        var pro = EditionWith("pro", CommercialEditionMatrix.Pro, onSale: true);
        var mileage = ModuleShadow("mileage");

        var listed = await HandleAsync([pro], mileage);

        var module = Assert.Single(listed);
        Assert.Equal("module", module.Category);
        Assert.Contains(module.Grants, g => g.Key == "module.mileage");
    }

    [Fact]
    public void The_public_contract_has_a_closed_list_of_fields()
    {
        var fields = typeof(PublicAddOnResponse)
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Select(p => p.Name)
            .Order();

        Assert.Equal(
            [
                "AllowsQuantity",
                "Category",
                "Code",
                "ComingSoonKeys",
                "Grants",
                "IncludedIn",
                "Labels",
                "MonthlyUsd",
                "MutexGroup",
                "PurchasableOn",
                "YearlyUsd",
            ],
            fields
        );
    }

    private static SubscriptionPlan EditionWith(string code, IReadOnlyCollection<EntitlementSeed> matrix, bool onSale)
    {
        var plan = Plan(code, onSale: onSale, modules: ["meetings"]);
        plan.RevisePlatformEntitlements(matrix, Guid.Empty, DateTime.UtcNow);
        return plan;
    }

    private static async Task<IReadOnlyList<PublicAddOnResponse>> HandleAsync(
        SubscriptionPlan[] plans,
        params AddOnDefinition[] addOns
    )
    {
        var result = await GetPublicAddOnsHandler.Handle(
            new GetPublicAddOnsQuery(),
            new InMemoryPlanRepo(plans),
            new FakeModuleRepo(Modules()),
            new FakeAddOnDefinitionRepository(addOns),
            new InMemoryCapabilityAvailability(),
            CancellationToken.None
        );
        return result.Value;
    }
}
