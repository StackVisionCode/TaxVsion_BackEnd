using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using TaxVision.Subscription.Application.AddOns.Commands.CreateFeatureAddOn;
using TaxVision.Subscription.Domain.AddOns;
using TaxVision.Subscription.Tests.TestDoubles;

namespace TaxVision.Subscription.Tests.Application;

/// <summary>
/// F8: alta de un add-on de feature por API. La clave tiene que existir en el registro, ser una feature y venderse con
/// Or. Nace en borrador: venderlo es publicarlo después, con motivo.
/// </summary>
public sealed class CreateFeatureAddOnHandlerTests
{
    [Fact]
    public async Task Creates_a_draft_that_grants_the_feature_with_or()
    {
        var addOns = new FakeAddOnDefinitionRepository();
        var audit = new InMemoryCatalogAuditLog();
        var bus = new CapturingMessageBus();

        var result = await HandleAsync(Command("feature.external_drive"), addOns, audit, bus);

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        var created = addOns.Added!;
        Assert.Equal(AddOnDefinitionStatus.Draft, created.Status);
        Assert.Equal("feature", created.Category);
        var grant = Assert.Single(created.Entitlements);
        Assert.Equal(
            ("feature.external_drive", "True", AddOnMergeStrategy.Or),
            (grant.Key.Value, grant.Value, grant.MergeStrategy)
        );
        Assert.Equal("Nube externa", created.Labels!.EsName);
        Assert.Single(audit.Entries);
        Assert.Single(bus.Published.OfType<CatalogChangedIntegrationEvent>());
    }

    [Theory]
    [InlineData("feature.unknown", "Entitlement.UnknownKey")]
    [InlineData("signature.requests_per_period", "AddOn.KeyIsNotAFeature")]
    [InlineData("signature.purge_allowed", "AddOn.KeyIsNotSold")]
    public async Task Rejects_a_key_that_cannot_be_sold_as_a_feature(string key, string code)
    {
        var addOns = new FakeAddOnDefinitionRepository();

        var result = await HandleAsync(Command(key), addOns, new InMemoryCatalogAuditLog(), new CapturingMessageBus());

        Assert.Equal(code, result.Error.Code);
        Assert.Null(addOns.Added);
    }

    [Fact]
    public async Task Rejects_labels_without_spanish()
    {
        var result = await HandleAsync(
            Command("feature.external_drive") with
            {
                EsName = " ",
            },
            new FakeAddOnDefinitionRepository(),
            new InMemoryCatalogAuditLog(),
            new CapturingMessageBus()
        );

        Assert.Equal("Catalog.LabelRequired", result.Error.Code);
    }

    private static CreateFeatureAddOnCommand Command(string key) =>
        new(
            "addon.drive.test",
            key,
            "External Drive",
            "Copies to your cloud.",
            "Nube externa",
            "Copias a tu nube.",
            9m,
            90m,
            MutexGroup: null,
            ActorUserId: Guid.NewGuid()
        );

    private static Task<BuildingBlocks.Results.Result<Guid>> HandleAsync(
        CreateFeatureAddOnCommand command,
        FakeAddOnDefinitionRepository addOns,
        InMemoryCatalogAuditLog audit,
        CapturingMessageBus bus
    ) =>
        CreateFeatureAddOnHandler.Handle(
            command,
            addOns,
            new FakeUnitOfWork(),
            audit,
            new FakeCorrelationContext(),
            bus,
            CancellationToken.None
        );
}
