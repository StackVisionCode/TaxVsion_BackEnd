using BuildingBlocks.Entitlements;
using Xunit;

namespace TaxVision.BuildingBlocks.Tests.Entitlements;

public sealed class EntitlementKeyRegistryTests
{
    [Fact]
    public void It_describes_the_40_existing_keys_once_each()
    {
        // Inv. 08 F4: clients.max_portal_accounts es la 40.
        Assert.Equal(40, EntitlementKeyRegistry.All.Count);
        Assert.Equal(40, EntitlementKeyRegistry.All.Select(d => d.Key).Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void Every_key_has_kind_unit_owner_and_labels()
    {
        foreach (var descriptor in EntitlementKeyRegistry.All)
        {
            Assert.True(Enum.IsDefined(descriptor.Kind), descriptor.Key);
            Assert.False(string.IsNullOrWhiteSpace(descriptor.OwnerContext), descriptor.Key);
            if (descriptor.Kind == EntitlementKind.Feature)
                Assert.Equal(EntitlementDataType.Bool, descriptor.ValueType);
            else
                Assert.False(string.IsNullOrWhiteSpace(descriptor.Unit), descriptor.Key);

            AssertLabel(descriptor.Labels.En, descriptor.Key);
            AssertLabel(descriptor.Labels.Es, descriptor.Key);
        }
    }

    [Fact]
    public void Only_the_keys_decided_by_the_owner_allow_unlimited()
    {
        // COM-007: solicitudes de firma. COM-011: buzones conectados. COM-009: cuotas de Communication.
        // COM-F8-AI: documentos con IA (Enterprise ilimitado).
        string[] decided =
        [
            "signature.requests_per_period",
            "email.max_connected_mailboxes",
            "communication.recording_minutes_per_period",
            "communication.transcript_minutes_per_period",
            "communication.max_concurrent_meetings",
            "financial.documents_per_month",
        ];

        Assert.All(
            EntitlementKeyRegistry.All,
            descriptor => Assert.Equal(decided.Contains(descriptor.Key), descriptor.AllowsUnlimited)
        );
    }

    [Fact]
    public void Every_existing_key_can_be_overridden_and_a_minimum_never_passes_its_maximum()
    {
        foreach (var descriptor in EntitlementKeyRegistry.All)
        {
            Assert.Equal(EntitlementOverrideRule.Replace, descriptor.OverrideRule);
            if (descriptor is { TechnicalMin: { } min, TechnicalMax: { } max })
                Assert.True(min <= max, descriptor.Key);
        }
    }

    [Theory]
    [InlineData("seats.max", 500L)]
    [InlineData("invitations.max_pending", 500L)]
    [InlineData("storage.max_bytes", 1099511627776L)]
    [InlineData("communication.max_meeting_minutes", 480L)]
    [InlineData("communication.max_participants_per_meeting", 100L)]
    [InlineData("communication.max_recording_minutes.meeting", 240L)]
    [InlineData("signature.max_documents_per_request", 100L)]
    [InlineData("signature.max_signers_per_request", 200L)]
    [InlineData("signature.max_pdf_bytes", 209715200L)]
    [InlineData("signature.max_pages_per_document", 1000L)]
    [InlineData("signature.max_token_hours", 8760L)]
    [InlineData("signature.min_retention_years", 20L)]
    public void Technical_maximum_is_the_one_decided_or_already_in_code(string key, long max)
    {
        Assert.Equal(max, EntitlementKeyRegistry.Find(key)!.TechnicalMax);
    }

    [Fact]
    public void Value_over_the_maximum_or_under_the_minimum_is_out_of_range()
    {
        var meeting = EntitlementKeyRegistry.Find("communication.max_meeting_minutes")!;

        Assert.Equal(EntitlementRangeVerdict.Within, meeting.CheckRange(EntitlementValue.Limited(480).Value));
        Assert.Equal(
            EntitlementRangeVerdict.ExceedsTechnicalMaximum,
            meeting.CheckRange(EntitlementValue.Limited(600).Value)
        );
        Assert.Equal(
            EntitlementRangeVerdict.BelowTechnicalMinimum,
            meeting.CheckRange(EntitlementValue.Limited(4).Value)
        );
        Assert.Equal(EntitlementRangeVerdict.UnlimitedNotAllowed, meeting.CheckRange(EntitlementValue.Unlimited));
    }

    [Fact]
    public void Concurrent_calls_have_the_maximum_decided_by_the_owner()
    {
        var calls = EntitlementKeyRegistry.Find("communication.max_concurrent_calls")!;

        Assert.Equal(EntitlementRangeVerdict.Within, calls.CheckRange(EntitlementValue.Limited(20).Value));
        Assert.Equal(EntitlementRangeVerdict.Within, calls.CheckRange(EntitlementValue.Limited(0).Value));
        Assert.Equal(
            EntitlementRangeVerdict.ExceedsTechnicalMaximum,
            calls.CheckRange(EntitlementValue.Limited(21).Value)
        );
    }

    [Fact]
    public void Every_numeric_key_has_a_technical_maximum()
    {
        var withoutMaximum = EntitlementKeyRegistry
            .All.Where(d =>
                d.Kind != EntitlementKind.Feature
                && d.ValueType is EntitlementDataType.Int or EntitlementDataType.Long
                && d.TechnicalMax is null
                && !d.AllowsUnlimited
            )
            .Select(d => d.Key)
            .ToList();

        Assert.Empty(withoutMaximum);
    }

    [Theory]
    [InlineData("module.email", true)]
    [InlineData("communication.calls_enabled", true)]
    [InlineData("signature.purge_allowed", true)]
    [InlineData("seats.max", false)]
    [InlineData("communication.max_meeting_minutes", false)]
    [InlineData("does.not.exist", false)]
    public void Modules_and_feature_keys_require_the_feature_grant(string key, bool expected)
    {
        Assert.Equal(expected, EntitlementKeyRegistry.RequiresFeatureGrant(key));
    }

    [Fact]
    public void Unknown_key_has_no_descriptor()
    {
        Assert.Null(EntitlementKeyRegistry.Find("does.not.exist"));
        Assert.Null(EntitlementKeyRegistry.Find(null));
    }

    private static void AssertLabel(EntitlementLabel label, string key)
    {
        Assert.InRange(label.Name.Length, 1, 60);
        Assert.InRange(label.Description.Length, 1, 200);
        Assert.False(string.IsNullOrWhiteSpace(label.Name), key);
    }
}
