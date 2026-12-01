using TaxVision.Postmaster.Domain.Providers;
using TaxVision.Postmaster.Domain.Sending;

namespace TaxVision.Postmaster.Tests.Domain;

/// <summary>La tabla de resolución del remitente (03 §8.2): una fila por caso.</summary>
public sealed class SenderResolutionPolicyTests
{
    [Theory]
    [InlineData(SenderPolicy.SystemOnly, true, true, DeliveryLane.SystemProvider, "system_only", false)]
    [InlineData(SenderPolicy.SystemBranded, true, true, DeliveryLane.SystemProvider, "system_branded", true)]
    [InlineData(SenderPolicy.OfficePreferred, false, true, DeliveryLane.SystemProvider, "no_entitlement", true)]
    [InlineData(SenderPolicy.OfficePreferred, true, false, DeliveryLane.SystemProvider, "no_mailbox", true)]
    [InlineData(SenderPolicy.OfficePreferred, true, true, DeliveryLane.TenantMailbox, "office_mailbox", true)]
    [InlineData(SenderPolicy.OfficeOnly, true, true, DeliveryLane.TenantMailbox, "office_only", false)]
    public void Each_row_of_the_table_resolves_its_lane_and_reason(
        SenderPolicy policy,
        bool hasEmailModule,
        bool hasOfficeMailbox,
        DeliveryLane lane,
        string reason,
        bool onBehalfOfOffice
    )
    {
        var decision = SenderResolutionPolicy.Resolve(policy, hasEmailModule, hasOfficeMailbox);

        Assert.Equal(lane, decision.Lane);
        Assert.Equal(reason, decision.Reason);
        Assert.Equal(onBehalfOfOffice, decision.OnBehalfOfOffice);
    }

    [Theory]
    [InlineData(null, ProviderScope.System, SenderPolicy.SystemOnly)]
    [InlineData(null, ProviderScope.TenantPreferred, SenderPolicy.OfficePreferred)]
    [InlineData(null, ProviderScope.TenantMailbox, SenderPolicy.OfficeOnly)]
    [InlineData("SystemBranded", ProviderScope.System, SenderPolicy.SystemBranded)]
    [InlineData("officepreferred", ProviderScope.System, SenderPolicy.OfficePreferred)]
    [InlineData("Potato", ProviderScope.TenantPreferred, SenderPolicy.SystemOnly)]
    public void The_request_policy_wins_and_a_missing_one_is_deduced_from_the_scope(
        string? requested,
        ProviderScope scope,
        SenderPolicy expected
    )
    {
        Assert.Equal(expected, SenderPolicies.FromRequest(requested, scope));
    }
}
