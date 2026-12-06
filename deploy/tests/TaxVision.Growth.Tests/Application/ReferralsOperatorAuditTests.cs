using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using TaxVision.Growth.Api.IntegrationEvents;
using TaxVision.Growth.Tests.Application.Fakes;
using TaxVision.Growth.Tests.Domain;
using TaxVision.Referrals.Application.Codes.RevokeReferralCode;
using TaxVision.Referrals.Application.Platform;
using TaxVision.Referrals.Application.Programs.ActivateTenantReferralProgram;
using TaxVision.Referrals.Application.Programs.CreateTenantReferralProgram;
using TaxVision.Referrals.Application.Programs.SuspendTenantReferralProgram;
using TaxVision.Referrals.Application.Programs.UpdateTenantReferralProgramPolicy;
using TaxVision.Referrals.Application.Rewards.ReviewRewardCase;
using TaxVision.Referrals.Domain.Rewards;

namespace TaxVision.Growth.Tests.Application;

/// <summary>
/// V2-F2-L06: las acciones de operador sobre referidos devuelven un registro de auditoría de plataforma (Wolverine lo
/// publica en cascada). Solo con sello y nunca dos veces por la misma clave.
/// </summary>
public sealed class ReferralsOperatorAuditTests
{
    private const string Reason = "Requested by the office";
    private static readonly PlatformOperatorStamp Stamp = new(
        Guid.Parse("8b2e3f40-5c6d-4e7f-9a01-b2c3d4e5f6a8"),
        "203.0.113.7",
        "trace-ops"
    );
    private static readonly FixedTimeProvider Clock = new(new DateTimeOffset(GrowthTestData.NowUtc.AddDays(2)));

    [Fact]
    public async Task Suspending_a_program_returns_one_record_for_the_program()
    {
        var program = GrowthTestData.CreateActiveTenantReferralProgram();
        var programs = new InMemoryReferralProgramRepository(program);

        var (result, audit) = await SuspendTenantReferralProgramHandler.Handle(
            new SuspendTenantReferralProgramCommand(program.Id, GrowthTestData.ActorId, "suspend-1", Reason, Stamp),
            programs,
            new FakeReferralIdempotencyExecutor(programs),
            Clock,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        Assert.NotNull(audit);
        Assert.Equal(ReferralsOperatorAudit.ProgramSuspended, audit.Action);
        Assert.Equal(ReferralsOperatorAudit.ReferralProgramResource, audit.ResourceType);
        Assert.Equal(program.Id.ToString(), audit.ResourceId);
        // Programa de plataforma: no afecta a una oficina en particular.
        Assert.Null(audit.TargetTenantId);
        Assert.Equal(Stamp.OperatorUserId, audit.OperatorUserId);
        Assert.Equal("Growth", audit.SourceService);
        Assert.Contains("Suspended", audit.AfterJson);
    }

    [Fact]
    public async Task A_replayed_program_suspension_does_not_record_again()
    {
        var program = GrowthTestData.CreateActiveTenantReferralProgram();
        var programs = new InMemoryReferralProgramRepository(program);
        var idempotency = new FakeReferralIdempotencyExecutor(programs);
        var command = new SuspendTenantReferralProgramCommand(
            program.Id,
            GrowthTestData.ActorId,
            "suspend-1",
            Reason,
            Stamp
        );

        var first = await SuspendTenantReferralProgramHandler.Handle(
            command,
            programs,
            idempotency,
            Clock,
            CancellationToken.None
        );
        var replay = await SuspendTenantReferralProgramHandler.Handle(
            command,
            programs,
            idempotency,
            Clock,
            CancellationToken.None
        );

        Assert.NotNull(first.OperatorAudit);
        Assert.True(replay.Result.IsSuccess);
        Assert.Null(replay.OperatorAudit);
        Assert.Equal(1, idempotency.ExecutedBodyCount);
    }

    [Fact]
    public async Task Without_a_stamp_a_program_action_has_no_record()
    {
        var program = GrowthTestData.CreateActiveTenantReferralProgram();
        var programs = new InMemoryReferralProgramRepository(program);

        var (result, audit) = await SuspendTenantReferralProgramHandler.Handle(
            new SuspendTenantReferralProgramCommand(program.Id, GrowthTestData.ActorId, "suspend-1"),
            programs,
            new FakeReferralIdempotencyExecutor(programs),
            Clock,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        Assert.Null(audit);
    }

    [Fact]
    public async Task Reviewing_a_reward_records_the_decision_for_the_office()
    {
        var reward = NewReward();

        var (result, notice, audit) = await ReviewRewardCaseHandler.Handle(
            new ReviewRewardCaseCommand(
                reward.TenantId,
                reward.Id,
                RewardReviewAction.Reject,
                "self referral detected",
                GrowthTestData.ActorId,
                "review-correlation",
                Stamp
            ),
            new InMemoryReferralRewardCaseRepository(reward),
            new NoOpUnitOfWork(),
            new ReferralNoticeEvents(),
            Clock,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        Assert.NotNull(notice);
        Assert.NotNull(audit);
        Assert.Equal(ReferralsOperatorAudit.RewardCaseReviewed, audit.Action);
        Assert.Equal(ReferralsOperatorAudit.RewardCaseResource, audit.ResourceType);
        Assert.Equal(reward.Id.ToString(), audit.ResourceId);
        Assert.Equal(reward.TenantId, audit.TargetTenantId);
        Assert.Contains("Reject", audit.AfterJson);
    }

    [Fact]
    public async Task A_failed_reward_review_has_no_record()
    {
        var reward = NewReward();

        var (result, _, audit) = await ReviewRewardCaseHandler.Handle(
            new ReviewRewardCaseCommand(
                reward.TenantId,
                Guid.NewGuid(),
                RewardReviewAction.Flag,
                "suspicious",
                GrowthTestData.ActorId,
                "review-correlation",
                Stamp
            ),
            new InMemoryReferralRewardCaseRepository(reward),
            new NoOpUnitOfWork(),
            new ReferralNoticeEvents(),
            Clock,
            CancellationToken.None
        );

        Assert.Equal("ReferralReward.NotFound", result.Error.Code);
        Assert.Null(audit);
    }

    [Fact]
    public async Task Revoking_an_office_code_targets_that_office()
    {
        var code = GrowthTestData.CreateReferralCode(GrowthTestData.CreateActiveTenantReferralProgram());

        var (result, audit) = await RevokeReferralCodeHandler.Handle(
            new RevokeReferralCodeCommand(code.TenantId, code.Id, "abuse reported", GrowthTestData.ActorId, Stamp),
            new InMemoryReferralCodeRepository(code),
            new NoOpUnitOfWork(),
            Clock,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        Assert.NotNull(audit);
        Assert.Equal(ReferralsOperatorAudit.CodeRevoked, audit.Action);
        Assert.Equal(code.Id.ToString(), audit.ResourceId);
        Assert.Equal(GrowthTestData.ReferrerTenantId, audit.TargetTenantId);
    }

    [Fact]
    public async Task Every_stamped_program_write_needs_the_operator_reason()
    {
        var program = GrowthTestData.CreateActiveTenantReferralProgram();
        var programs = new InMemoryReferralProgramRepository(program);
        var idempotency = new FakeReferralIdempotencyExecutor(programs);
        var actor = GrowthTestData.ActorId;

        var created = await CreateTenantReferralProgramHandler.Handle(
            new CreateTenantReferralProgramCommand(
                "PARTNER-2027",
                "Partner program",
                GrowthTestData.NowUtc,
                null,
                null,
                actor,
                "create-1",
                Operator: Stamp
            ),
            programs,
            idempotency,
            Clock,
            CancellationToken.None
        );
        var updated = await UpdateTenantReferralProgramPolicyHandler.Handle(
            new UpdateTenantReferralProgramPolicyCommand(
                program.Id,
                new TenantReferralProgramPolicyInput(WaitingPeriodDays: 7),
                actor,
                "update-1",
                "short",
                Stamp
            ),
            programs,
            idempotency,
            Clock,
            CancellationToken.None
        );
        var activated = await ActivateTenantReferralProgramHandler.Handle(
            new ActivateTenantReferralProgramCommand(program.Id, actor, "activate-1", Operator: Stamp),
            programs,
            idempotency,
            Clock,
            CancellationToken.None
        );
        var suspended = await SuspendTenantReferralProgramHandler.Handle(
            new SuspendTenantReferralProgramCommand(program.Id, actor, "suspend-2", Operator: Stamp),
            programs,
            idempotency,
            Clock,
            CancellationToken.None
        );

        Assert.Equal("Platform.ReasonInvalid", created.Result.Error.Code);
        Assert.Equal("Platform.ReasonInvalid", updated.Result.Error.Code);
        Assert.Equal("Platform.ReasonInvalid", activated.Result.Error.Code);
        Assert.Equal("Platform.ReasonInvalid", suspended.Result.Error.Code);
        Assert.Equal(0, idempotency.ExecutedBodyCount);
    }

    [Fact]
    public async Task The_operator_reason_travels_in_the_program_record()
    {
        var program = GrowthTestData.CreateActiveTenantReferralProgram();
        var programs = new InMemoryReferralProgramRepository(program);

        var (_, audit) = await SuspendTenantReferralProgramHandler.Handle(
            new SuspendTenantReferralProgramCommand(program.Id, GrowthTestData.ActorId, "suspend-1", Reason, Stamp),
            programs,
            new FakeReferralIdempotencyExecutor(programs),
            Clock,
            CancellationToken.None
        );

        Assert.NotNull(audit);
        Assert.Equal(Reason, audit.Reason);
    }

    [Fact]
    public async Task Revoking_an_office_code_needs_a_reason_of_ten_characters()
    {
        var code = GrowthTestData.CreateReferralCode(GrowthTestData.CreateActiveTenantReferralProgram());

        var (result, audit) = await RevokeReferralCodeHandler.Handle(
            new RevokeReferralCodeCommand(code.TenantId, code.Id, "abuse", GrowthTestData.ActorId, Stamp),
            new InMemoryReferralCodeRepository(code),
            new NoOpUnitOfWork(),
            Clock,
            CancellationToken.None
        );

        Assert.Equal("Platform.ReasonInvalid", result.Error.Code);
        Assert.Null(audit);
    }

    [Fact]
    public async Task Reviewing_a_reward_needs_a_reason_of_ten_characters()
    {
        var reward = NewReward();

        var (result, _, audit) = await ReviewRewardCaseHandler.Handle(
            new ReviewRewardCaseCommand(
                reward.TenantId,
                reward.Id,
                RewardReviewAction.Flag,
                "odd",
                GrowthTestData.ActorId,
                "review-correlation",
                Stamp
            ),
            new InMemoryReferralRewardCaseRepository(reward),
            new NoOpUnitOfWork(),
            new ReferralNoticeEvents(),
            Clock,
            CancellationToken.None
        );

        Assert.Equal("Platform.ReasonInvalid", result.Error.Code);
        Assert.Null(audit);
    }

    private static ReferralRewardCase NewReward()
    {
        var program = GrowthTestData.CreateActiveTenantReferralProgram();
        var attribution = GrowthTestData.CreateActiveAttribution(program, GrowthTestData.CreateReferralCode(program));
        var qualification = GrowthTestData.CreateQualifiedReferral(program, attribution);
        Assert.True(attribution.MarkQualified(GrowthTestData.ActorId, GrowthTestData.NowUtc.AddDays(1)).IsSuccess);
        return ReferralRewardCase
            .Request(
                program,
                attribution,
                qualification,
                "review-case",
                GrowthTestData.Sha('7'),
                GrowthTestData.ActorId,
                GrowthTestData.NowUtc.AddDays(1)
            )
            .Value;
    }

    private sealed class NoOpUnitOfWork : IUnitOfWork
    {
        public Task<int> SaveChangesAsync(CancellationToken ct = default) => Task.FromResult(0);
    }
}
