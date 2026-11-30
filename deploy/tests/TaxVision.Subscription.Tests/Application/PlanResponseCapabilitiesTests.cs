using TaxVision.Subscription.Application.Plans.Queries;
using TaxVision.Subscription.Domain.Catalog;
using TaxVision.Subscription.Domain.Plans;
using TaxVision.Subscription.Tests.TestDoubles;
using static TaxVision.Subscription.Tests.TestDoubles.CommercialCatalogFixture;

namespace TaxVision.Subscription.Tests.Application;

/// <summary>
/// F10: <c>PlanResponse</c> trae módulos y capacidades con sus textos en/es, para que el landing compare planes sin
/// diccionarios fijos. Ilimitado viaja como estado, nunca como número, y no se exponen máximos técnicos.
/// </summary>
public sealed class PlanResponseCapabilitiesTests
{
    [Fact]
    public async Task Capabilities_carry_their_state_labels_and_no_technical_limits()
    {
        var enterprise = Plan("enterprise", onSale: true, modules: ["meetings"]);
        enterprise.RevisePlatformEntitlements(CommercialEditionMatrix.Enterprise, Guid.Empty, DateTime.UtcNow);

        var plan = Assert.Single(await HandleAsync(enterprise));

        var signatures = plan.Capabilities!.Single(c => c.Key == "signature.requests_per_period");
        Assert.Equal(("Unlimited", (long?)null), (signatures.Value.State, signatures.Value.Limit));
        Assert.Equal("Solicitudes de firma", signatures.Labels.Es.Name);
        var seats = plan.Capabilities!.Single(c => c.Key == "seats.max");
        Assert.Equal(("Limited", (long?)3), (seats.Value.State, seats.Value.Limit));
        var drive = plan.Capabilities!.Single(c => c.Key == "feature.external_drive");
        Assert.Equal("Enabled", drive.Value.State);
        Assert.DoesNotContain(typeof(PlanCapabilityResponse).GetProperties(), p => p.Name.Contains("Technical"));
    }

    [Fact]
    public async Task Modules_and_the_plan_come_with_english_and_spanish_names()
    {
        var meetings = Module.Create("meetings", "Meetings", "Video meetings.").Value;
        meetings.MarkAsCommercial();
        meetings.SetLabels(
            LocalizedLabel.Create("Video meetings", "Meet online.", "Reuniones por vídeo", "Reúnete en línea.").Value
        );
        var enterprise = Plan("enterprise", onSale: true, modules: ["meetings"]);
        enterprise.SetLabels(
            LocalizedLabel.Create("Enterprise", "All in.", "Enterprise", "Todo incluido.").Value,
            Guid.Empty,
            DateTime.UtcNow
        );

        var plan = Assert.Single(await HandleAsync(enterprise, meetings));

        Assert.Equal("Todo incluido.", plan.Labels!.Es.Description);
        var module = plan.Modules!.Single(m => m.Code == "meetings");
        Assert.Equal("Reuniones por vídeo", module.Labels.Es.Name);
        // Sin textos propios, el módulo usa su nombre en los dos idiomas.
        Assert.Equal("Customers", plan.Modules!.Single(m => m.Code == "customers").Labels.Es.Name);
        // El landing viejo sigue leyendo los campos de siempre.
        Assert.Contains("meetings", plan.EnabledModules);
    }

    private static async Task<IReadOnlyList<PlanResponse>> HandleAsync(SubscriptionPlan plan, params Module[] extra)
    {
        Module[] catalog = [Module.Create("customers", "Customers", "Customer directory.").Value, .. extra];
        var result = await GetPlansHandler.Handle(
            new GetPlansQuery(),
            new InMemoryPlanRepo(plan),
            new FakeModuleRepo(catalog),
            CancellationToken.None
        );
        return result.Value;
    }
}
