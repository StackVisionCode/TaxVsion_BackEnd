using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using BuildingBlocks.Results;
using TaxVision.Subscription.Application.Subscriptions.Commands.ChangePlan;
using TaxVision.Subscription.Application.Subscriptions.Operator;
using TaxVision.Subscription.Domain.Subscriptions;
using TaxVision.Subscription.Tests.TestDoubles;
using Wolverine;

namespace TaxVision.Subscription.Tests.Application;

/// <summary>
/// PW-05 (D-20): el cambio de plan de un operador no cobra a la oficina. Queda pendiente hasta que un administrador de
/// la oficina lo apruebe; si nadie lo aprueba en 7 días, vence sin cobrar.
/// </summary>
public sealed class OperatorPlanChangeApprovalTests
{
    private static readonly Guid OperatorId = Guid.NewGuid();
    private static readonly Guid AdminId = Guid.NewGuid();
    private const string Reason = "Customer asked by phone, ticket 123";

    [Fact]
    public async Task The_operator_change_does_not_reach_the_charge()
    {
        var world = PlanChangePreviewTests.Scenario(mailboxesInUse: 5);
        var proposals = new InMemoryOperatorPlanChangeProposalRepo();
        var charged = false;
        var bus = new TestMessageContext();
        bus.WhenInvokedMessageOf<ChangePlanCommand>(_ => charged = true)
            .RespondWith(Result.Success(new ChangePlanResult(AwaitingPayment: true, Guid.NewGuid())));

        var result = await ProposeAsync(world, proposals, bus);

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        Assert.False(charged);
        var proposal = Assert.Single(proposals.Proposals);
        Assert.Equal(OperatorPlanChangeProposalStatus.Pending, proposal.Status);
        Assert.Equal("pro", proposal.PlanCode);
        Assert.Equal(proposal.CreatedAtUtc.AddDays(7), proposal.ExpiresAtUtc);
        Assert.Equal(result.Value.ProposalId, proposal.Id);
    }

    [Fact]
    public async Task The_office_is_told_with_the_price_and_the_deadline()
    {
        var world = PlanChangePreviewTests.Scenario(mailboxesInUse: 5);
        var proposals = new InMemoryOperatorPlanChangeProposalRepo();
        var bus = new CapturingMessageBus();

        await ProposeAsync(world, proposals, bus);

        var proposal = proposals.Proposals.Single();
        var notice = Assert.Single(bus.Published.OfType<TenantSubscriptionStatusChangedIntegrationEvent>());
        Assert.Equal(nameof(SubscriptionChangeReason.OperatorPlanChangeProposed), notice.Reason);
        Assert.Equal(world.Office.TenantId, notice.TenantId);
        Assert.Equal(proposal.ExpiresAtUtc, notice.AccessEndsAtUtc);
        Assert.Equal(
            (proposal.AmountCents / 100m).ToString("F2", System.Globalization.CultureInfo.InvariantCulture),
            notice.Amount
        );
        var audit = Assert.Single(bus.Published.OfType<PlatformOperatorActionRecordedIntegrationEvent>());
        Assert.Equal("subscription.plan_change_proposed_by_operator", audit.Action);
    }

    [Fact]
    public async Task A_new_proposal_replaces_the_pending_one()
    {
        var world = PlanChangePreviewTests.Scenario(mailboxesInUse: 5);
        var proposals = new InMemoryOperatorPlanChangeProposalRepo();

        await ProposeAsync(world, proposals, new TestMessageContext());
        await ProposeAsync(world, proposals, new TestMessageContext());

        Assert.Equal(2, proposals.Proposals.Count);
        Assert.Equal(OperatorPlanChangeProposalStatus.Superseded, proposals.Proposals[0].Status);
        Assert.Equal(OperatorPlanChangeProposalStatus.Pending, proposals.Proposals[1].Status);
    }

    [Fact]
    public async Task Approving_runs_the_office_change_on_behalf_of_the_admin()
    {
        var world = PlanChangePreviewTests.Scenario(mailboxesInUse: 5);
        var proposals = new InMemoryOperatorPlanChangeProposalRepo();
        await ProposeAsync(world, proposals, new TestMessageContext());
        var proposal = proposals.Proposals.Single();
        ChangePlanCommand? charged = null;
        var bus = new TestMessageContext();
        bus.WhenInvokedMessageOf<ClaimOperatorPlanChangeCommand>().RespondWith(Result.Success());
        bus.WhenInvokedMessageOf<ChangePlanCommand>(command =>
            {
                charged = command;
                return true;
            })
            .RespondWith(Result.Success(new ChangePlanResult(AwaitingPayment: false, null)));

        var result = await ApproveOperatorPlanChangeHandler.Handle(
            new ApproveOperatorPlanChangeCommand(world.Office.TenantId, proposal.Id, AdminId),
            proposals,
            world.Previewer,
            bus,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        Assert.NotNull(charged);
        Assert.Equal(AdminId, charged!.RequestedByUserId);
        Assert.Equal("pro", charged.PlanCode);
        Assert.Null(charged.Operator);
    }

    [Fact]
    public void A_proposal_left_for_more_than_seven_days_expires_without_charging()
    {
        var proposal = Proposal(createdAtUtc: DateTime.UtcNow.AddDays(-8));

        var approved = proposal.Approve(AdminId, DateTime.UtcNow);

        Assert.True(approved.IsFailure);
        Assert.Equal("Subscription.OperatorPlanChangeExpired", approved.Error.Code);
        Assert.Equal(OperatorPlanChangeProposalStatus.Expired, proposal.Status);
        Assert.False(proposal.IsOpen(DateTime.UtcNow));
    }

    [Fact]
    public async Task Claiming_an_expired_proposal_stops_before_the_charge()
    {
        var world = PlanChangePreviewTests.Scenario(mailboxesInUse: 5);
        var proposals = new InMemoryOperatorPlanChangeProposalRepo();
        var proposal = Proposal(createdAtUtc: DateTime.UtcNow.AddDays(-8), tenantId: world.Office.TenantId);
        proposals.Proposals.Add(proposal);

        var claimed = await ClaimOperatorPlanChangeHandler.Handle(
            new ClaimOperatorPlanChangeCommand(world.Office.TenantId, proposal.Id, AdminId),
            proposals,
            new FakeUnitOfWork(),
            CancellationToken.None
        );

        Assert.Equal("Subscription.OperatorPlanChangeExpired", claimed.Error.Code);
        Assert.Null(
            await GetOperatorPlanChangeProposalHandler.Handle(
                new GetOperatorPlanChangeProposalQuery(world.Office.TenantId),
                proposals,
                CancellationToken.None
            )
        );
    }

    [Fact]
    public async Task Rejecting_closes_the_proposal_and_a_second_decision_fails()
    {
        var proposal = Proposal(createdAtUtc: DateTime.UtcNow);
        var proposals = new InMemoryOperatorPlanChangeProposalRepo();
        proposals.Proposals.Add(proposal);

        var rejected = await RejectOperatorPlanChangeHandler.Handle(
            new RejectOperatorPlanChangeCommand(proposal.TenantId, proposal.Id, AdminId),
            proposals,
            new FakeUnitOfWork(),
            CancellationToken.None
        );

        Assert.True(rejected.IsSuccess);
        Assert.Equal(OperatorPlanChangeProposalStatus.Rejected, proposal.Status);
        Assert.Equal(AdminId, proposal.DecidedByUserId);
        Assert.Equal(
            "Subscription.OperatorPlanChangeNotPending",
            proposal.Approve(AdminId, DateTime.UtcNow).Error.Code
        );
    }

    private static OperatorPlanChangeProposal Proposal(DateTime createdAtUtc, Guid? tenantId = null) =>
        OperatorPlanChangeProposal
            .Propose(
                tenantId ?? Guid.NewGuid(),
                "pro",
                "Pro",
                "Monthly",
                "Upgrade",
                6900,
                "USD",
                true,
                null,
                Reason,
                OperatorId,
                createdAtUtc
            )
            .Value;

    private static async Task<Result<OperatorPlanChangeProposed>> ProposeAsync(
        PlanChangePreviewTests.World world,
        InMemoryOperatorPlanChangeProposalRepo proposals,
        IMessageBus bus
    )
    {
        var preview = (
            await world.Previewer.PreviewAsync(
                world.Office.TenantId,
                "pro",
                null,
                DateTime.UtcNow,
                CancellationToken.None
            )
        ).Value;
        return await ChangePlanByOperatorHandler.Handle(
            new ChangePlanByOperatorCommand(
                world.Office.TenantId,
                "pro",
                null,
                preview.PreviewToken,
                Reason,
                OperatorId,
                new PlatformOperatorStamp(OperatorId, "127.0.0.1", "corr")
            ),
            world.Previewer,
            proposals,
            new FakeSubscriptionRepo(world.Office),
            new FakeUnitOfWork(),
            bus,
            new FakeCorrelationContext(),
            CancellationToken.None
        );
    }
}
