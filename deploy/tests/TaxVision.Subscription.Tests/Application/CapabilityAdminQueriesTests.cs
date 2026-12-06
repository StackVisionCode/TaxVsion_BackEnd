using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Application.Catalog.Capabilities;
using TaxVision.Subscription.Domain.AddOns;
using TaxVision.Subscription.Domain.ValueObjects;
using TaxVision.Subscription.Tests.TestDoubles;

namespace TaxVision.Subscription.Tests.Application;

public sealed class CapabilityAdminQueriesTests
{
    private const string CrmMobile = "access.crm_mobile";
    private const string ClientMobile = "access.client_mobile";

    private static readonly AddOnDefinition Crm = Feature("addon.access.crm_mobile", CrmMobile);
    private static readonly AddOnDefinition Client = Feature("addon.access.client_mobile", ClientMobile);
    private static readonly AddOnDefinition Bundle = Feature("addon.access.mobile_bundle", ClientMobile, CrmMobile);

    [Fact]
    public async Task The_list_shows_each_capability_with_its_state_and_the_add_ons_that_give_it()
    {
        var items = await ListCapabilitiesHandler.Handle(
            new ListCapabilitiesQuery(),
            new FakeModuleRepo(),
            InMemoryCapabilityAvailability.WithPaused(CrmMobile),
            new FakeAddOnDefinitionRepository(Crm, Client, Bundle),
            CancellationToken.None
        );

        var crm = Assert.Single(items, item => item.Key == CrmMobile);
        Assert.Equal("ComingSoon", crm.Status);
        Assert.Equal("Not finished", crm.Reason);
        Assert.NotNull(crm.Id);
        Assert.Equal(["addon.access.crm_mobile", "addon.access.mobile_bundle"], crm.AddOnCodes);
        Assert.Equal("CRM mobile app", crm.NameEn);

        var client = Assert.Single(items, item => item.Key == ClientMobile);
        Assert.Equal("Available", client.Status);
        Assert.Null(client.Id);
    }

    [Fact]
    public async Task The_pause_preview_counts_offices_charges_and_what_leaves_the_store()
    {
        var reader = new FakeImpactReader(officesWithKeyOn: 7)
        {
            Owned =
            [
                new OwnedAddOn(Guid.NewGuid(), Crm.Id, AddOnStatus.Active),
                new OwnedAddOn(Guid.NewGuid(), Crm.Id, AddOnStatus.PastDue),
                new OwnedAddOn(Guid.NewGuid(), Bundle.Id, AddOnStatus.Active),
            ],
        };

        var preview = await Preview(new InMemoryCapabilityAvailability(), reader, CrmMobile);

        Assert.True(preview.Pausing);
        Assert.Equal(7, preview.OfficesWithAccess);
        Assert.Equal(2, preview.AddOnsStopCharging);
        Assert.Equal(2, preview.OfficesStopCharging);
        Assert.Equal(0, preview.AddOnsResume);
        Assert.Equal(["addon.access.crm_mobile"], preview.RemovedFromSale);
        Assert.Equal(["addon.access.mobile_bundle"], preview.ComingSoonIn);
        Assert.Empty(preview.ReturnToSale);
    }

    [Fact]
    public async Task The_resume_preview_counts_the_add_ons_that_come_back()
    {
        var reader = new FakeImpactReader(officesWithKeyOn: 0)
        {
            Owned = [new OwnedAddOn(Guid.NewGuid(), Crm.Id, AddOnStatus.Paused)],
        };

        var preview = await Preview(InMemoryCapabilityAvailability.WithPaused(CrmMobile), reader, CrmMobile);

        Assert.False(preview.Pausing);
        Assert.Equal(1, preview.AddOnsResume);
        Assert.Equal(["addon.access.crm_mobile"], preview.ReturnToSale);
        Assert.Empty(preview.RemovedFromSale);
    }

    [Fact]
    public async Task A_key_that_cannot_be_paused_has_no_preview()
    {
        var result = await PreviewCapabilityChangeHandler.Handle(
            new PreviewCapabilityChangeQuery("signature.requests_per_period"),
            new FakeModuleRepo(),
            new InMemoryCapabilityAvailability(),
            new FakeAddOnDefinitionRepository(),
            new FakeImpactReader(0),
            CancellationToken.None
        );

        Assert.Equal(CapabilityCatalog.NotPausableCode, result.Error.Code);
    }

    private static async Task<CapabilityImpactPreview> Preview(
        InMemoryCapabilityAvailability capabilities,
        FakeImpactReader reader,
        string key
    )
    {
        var result = await PreviewCapabilityChangeHandler.Handle(
            new PreviewCapabilityChangeQuery(key),
            new FakeModuleRepo(),
            capabilities,
            new FakeAddOnDefinitionRepository(Crm, Client, Bundle),
            reader,
            CancellationToken.None
        );
        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        return result.Value;
    }

    private static AddOnDefinition Feature(string code, params string[] keys)
    {
        var definition = AddOnDefinition
            .Create(
                AddOnCode.Create(code).Value,
                code,
                "desc",
                "feature",
                allowMultipleInstances: false,
                [BillingCycle.Monthly],
                Guid.Empty,
                DateTime.UtcNow
            )
            .Value;
        foreach (var key in keys)
            definition.AddFeature(AddOnFeature.Create(definition.Id, EntitlementKey.Create(key).Value, true).Value);
        definition.Publish(Guid.Empty, DateTime.UtcNow);
        return definition;
    }

    private sealed class FakeImpactReader(int officesWithKeyOn) : ICapabilityImpactReader
    {
        public IReadOnlyList<OwnedAddOn> Owned { get; init; } = [];

        public Task<int> CountOfficesWithKeyOnAsync(string key, CancellationToken ct = default) =>
            Task.FromResult(officesWithKeyOn);

        public Task<IReadOnlyList<OwnedAddOn>> ListOwnedAddOnsAsync(
            IReadOnlyCollection<Guid> addOnDefinitionIds,
            CancellationToken ct = default
        ) =>
            Task.FromResult<IReadOnlyList<OwnedAddOn>>([
                .. Owned.Where(o => addOnDefinitionIds.Contains(o.AddOnDefinitionId)),
            ]);
    }
}
