using TaxVision.Campaigns.Domain.Campaigns;
using TaxVision.Campaigns.Domain.Runs;
using TaxVision.Campaigns.Domain.Runs.Events;

namespace TaxVision.Campaigns.Tests.Domain;

/// <summary>PW-06 (D-39): un mensaje que se pierde después de cerrar el run ya se cobró; hay que devolverlo.</summary>
public sealed class CampaignRunUndeliveredUnitTests
{
    [Fact]
    public void A_unit_lost_after_the_run_closed_is_announced_once()
    {
        var run = RunWith("+15550000001", "+15550000002");
        foreach (var unit in run.Recipients)
            run.ApplyResult(unit.DispatchId, DispatchOutcome.Accepted, null, null);

        var lost = run.Recipients.First();
        run.ApplyResult(lost.DispatchId, DispatchOutcome.Failed, null, "undeliverable");
        run.ApplyResult(lost.DispatchId, DispatchOutcome.Failed, null, "undeliverable");

        var announced = Assert.Single(run.DomainEvents.OfType<CampaignUnitLostDomainEvent>());
        Assert.Equal((run.TenantId, run.Id, lost.Id), (announced.TenantId, announced.RunId, announced.RecipientId));
    }

    [Fact]
    public void A_unit_lost_before_the_run_closes_is_not_announced()
    {
        var run = RunWith("+15550000001", "+15550000002");

        run.ApplyResult(run.Recipients.First().DispatchId, DispatchOutcome.Accepted, null, null);
        run.ApplyResult(run.Recipients.First().DispatchId, DispatchOutcome.Failed, null, "undeliverable");

        Assert.Empty(run.DomainEvents.OfType<CampaignUnitLostDomainEvent>());
    }

    private static CampaignRun RunWith(params string[] phones)
    {
        var run = CampaignRun
            .Start(
                Guid.NewGuid(),
                Guid.NewGuid(),
                Guid.NewGuid(),
                "Manual",
                phones.Select(p => new RunRecipientDraft(p, CampaignChannel.Sms, null, p)).ToList()
            )
            .Value;
        run.MarkFundsReserved();
        foreach (var unit in run.Recipients)
            run.MarkDispatched(unit.Id);
        return run;
    }
}
