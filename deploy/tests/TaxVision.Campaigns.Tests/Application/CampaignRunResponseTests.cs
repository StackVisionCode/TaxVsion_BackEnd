using TaxVision.Campaigns.Application.Runs;
using TaxVision.Campaigns.Domain.Campaigns;
using TaxVision.Campaigns.Domain.Runs;

namespace TaxVision.Campaigns.Tests.Application;

/// <summary>
/// El informe del run muestra a quién fue cada unidad (en Push, el nombre del cliente) y, por canal, los totales por
/// estado, el desglose por motivo y, en Push, los dispositivos intentados y aceptados.
/// </summary>
public sealed class CampaignRunResponseTests
{
    [Fact]
    public void Each_unit_carries_the_recipient_name()
    {
        var run = CampaignRun
            .Start(
                Guid.NewGuid(),
                Guid.NewGuid(),
                Guid.NewGuid(),
                "Manual",
                [new RunRecipientDraft(Guid.NewGuid().ToString("N"), CampaignChannel.Push, null, null, "Ana Diaz")]
            )
            .Value;

        var response = CampaignRunResponse.From(run);

        Assert.Equal("Ana Diaz", Assert.Single(response.Recipients).Name);
    }

    [Fact]
    public void Report_counts_each_channel_by_state_and_reason_with_push_devices()
    {
        var run = CampaignRun
            .Start(
                Guid.NewGuid(),
                Guid.NewGuid(),
                Guid.NewGuid(),
                "Manual",
                [
                    new RunRecipientDraft("e1", CampaignChannel.Email, "a@x.com", null),
                    new RunRecipientDraft("p1", CampaignChannel.Push, null, null),
                    new RunRecipientDraft("p2", CampaignChannel.Push, null, null),
                    new RunRecipientDraft("p3", CampaignChannel.Push, null, null),
                    new RunRecipientDraft("p4", CampaignChannel.Push, null, null),
                    new RunRecipientDraft("p5", CampaignChannel.Push, null, null, SkipReason: "no_customer_account"),
                ]
            )
            .Value;
        run.MarkFundsReserved();
        Settle(run, "e1", DispatchOutcome.Accepted);
        Settle(run, "p1", DispatchOutcome.Accepted, devices: PushDeviceCounts.From(3, 2));
        Settle(run, "p2", DispatchOutcome.Accepted, devices: PushDeviceCounts.From(1, 1));
        Settle(run, "p3", DispatchOutcome.Skipped, "no_device");
        Settle(run, "p4", DispatchOutcome.Failed, "token_invalid", PushDeviceCounts.From(1, 0));

        var report = CampaignRunResponse.From(run).ByChannel!;

        var push = report.Single(c => c.Channel == "Push");
        Assert.Equal((5, 0, 2, 2, 1), (push.Total, push.Pending, push.Accepted, push.Skipped, push.Failed));
        Assert.Equal(
            [("Failed", "token_invalid", 1), ("Skipped", "no_customer_account", 1), ("Skipped", "no_device", 1)],
            push.Reasons.Select(r => (r.State, r.Reason, r.Count)).ToList()
        );
        Assert.Equal((5, 3), (push.DevicesAttempted, push.DevicesAccepted));
        var email = report.Single(c => c.Channel == "Email");
        Assert.Equal((1, 1, null, null), (email.Total, email.Accepted, email.DevicesAttempted, email.DevicesAccepted));
    }

    [Fact]
    public void A_replayed_result_without_devices_keeps_the_counts()
    {
        var run = CampaignRun
            .Start(
                Guid.NewGuid(),
                Guid.NewGuid(),
                Guid.NewGuid(),
                "Manual",
                [new RunRecipientDraft("p1", CampaignChannel.Push, null, null)]
            )
            .Value;
        run.MarkFundsReserved();
        Settle(run, "p1", DispatchOutcome.Accepted, devices: PushDeviceCounts.From(2, 2));
        var unit = run.Recipients.Single();
        run.ApplyResult(unit.DispatchId, DispatchOutcome.Accepted, null, null);

        var recipient = Assert.Single(CampaignRunResponse.From(run).Recipients);
        Assert.Equal((2, 2), (recipient.DevicesAttempted, recipient.DevicesAccepted));
    }

    private static void Settle(
        CampaignRun run,
        string contactRef,
        DispatchOutcome outcome,
        string? reason = null,
        PushDeviceCounts? devices = null
    )
    {
        var unit = run.Recipients.Single(r => r.ContactRef == contactRef);
        run.MarkDispatched(unit.Id);
        run.ApplyResult(unit.DispatchId, outcome, null, reason, devices);
    }
}
