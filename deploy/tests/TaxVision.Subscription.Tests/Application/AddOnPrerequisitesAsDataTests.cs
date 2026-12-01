using TaxVision.Subscription.Application.AddOns;
using TaxVision.Subscription.Application.Catalog.Revisions;
using TaxVision.Subscription.Domain.AddOns;
using TaxVision.Subscription.Domain.Catalog;
using TaxVision.Subscription.Domain.Entitlements;
using TaxVision.Subscription.Domain.ValueObjects;
using TaxVision.Subscription.Tests.TestDoubles;
using static TaxVision.Subscription.Tests.TestDoubles.CommercialCatalogFixture;

namespace TaxVision.Subscription.Tests.Application;

/// <summary>
/// Inv. 08 F2 (A-5): los requisitos viven en la definición. La revisión siembra los de siempre en lo que ya existe y la
/// elegibilidad lee el dato, no una tabla en código.
/// </summary>
public sealed class AddOnPrerequisitesAsDataTests
{
    [Fact]
    public async Task The_revision_seeds_the_same_prerequisites_the_code_used_and_skips_what_has_them()
    {
        var mailbox = WithoutPrerequisites("addon.email.mailbox", "email.max_connected_mailboxes");
        var recording = WithoutPrerequisites(
            "addon.communication.recording",
            "communication.recording_minutes_per_period"
        );
        var storage = WithoutPrerequisites("addon.storage.small", "storage.max_bytes");
        var already = Published(CommercialAddOnCatalog.ClientAccounts);
        var addOns = new FakeAddOnDefinitionRepository(mailbox, recording, storage, already);

        var first = await ApplyAsync(new AddOnPrerequisitesAsDataRevision(), [], addOns: addOns);
        var again = await ApplyAsync(new AddOnPrerequisitesAsDataRevision(), [], addOns: addOns);

        Assert.Equal("seeded 2", first.Value);
        Assert.Equal("seeded 0", again.Value);
        Assert.Equal(["module.email"], mailbox.Prerequisites.AllOf);
        Assert.Equal(["module.meetings", "communication.recording_enabled"], recording.Prerequisites.AllOf);
        Assert.True(storage.Prerequisites.IsEmpty);
        Assert.Equal(["access.client_portal", "access.client_mobile"], already.Prerequisites.AnyOf);
    }

    [Fact]
    public void Eligibility_reads_the_definition_not_the_code_table()
    {
        var withoutData = WithoutPrerequisites("addon.email.mailbox", "email.max_connected_mailboxes");
        var withData = Published(CommercialAddOnCatalog.Mailbox);
        var values = new Dictionary<string, string> { ["module.email"] = "False" };

        Assert.Null(AddOnEligibilityRules.MissingPrerequisite(withoutData, values));
        Assert.Equal("module.email", AddOnEligibilityRules.MissingPrerequisite(withData, values));
    }

    // Un add-on creado antes de la Inv. 08: sin requisitos guardados.
    private static AddOnDefinition WithoutPrerequisites(string code, string key)
    {
        var nowUtc = DateTime.UtcNow;
        var definition = AddOnDefinition
            .Create(AddOnCode.Create(code).Value, code, code, "quota", true, [BillingCycle.Monthly], Guid.Empty, nowUtc)
            .Value;
        definition.AddEntitlementDefinition(
            AddOnEntitlementDefinition
                .Create(
                    definition.Id,
                    EntitlementKey.Create(key).Value,
                    EntitlementValueType.Int,
                    "1",
                    AddOnMergeStrategy.Sum
                )
                .Value
        );
        definition.Publish(Guid.Empty, nowUtc);
        return definition;
    }
}
