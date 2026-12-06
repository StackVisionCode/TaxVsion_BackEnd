using BuildingBlocks.Tenancy;
using TaxVision.Auth.Domain.Platform;

namespace TaxVision.Auth.Tests.Domain;

/// <summary>
/// V2-F4-L05: la revisión trimestral de accesos registra quién revisó, cuándo y una decisión por cada operador activo.
/// Retirar deja constancia; no desactiva a nadie.
/// </summary>
public sealed class PlatformAccessReviewTests
{
    public const string Reason = "Quarterly access review for Q4 2026.";

    public static readonly Guid Reviewer = Guid.Parse("5b1f0c2a-3d4e-4f50-8a61-7b8c9d0e1f21");
    public static readonly Guid OperatorA = Guid.Parse("5b1f0c2a-3d4e-4f50-8a61-7b8c9d0e1f22");
    public static readonly Guid OperatorB = Guid.Parse("5b1f0c2a-3d4e-4f50-8a61-7b8c9d0e1f23");
    public static readonly DateTime Now = new(2026, 12, 4, 15, 0, 0, DateTimeKind.Utc);

    public static IReadOnlyCollection<Guid> ActiveOperators => [Reviewer, OperatorA, OperatorB];

    public static IReadOnlyList<AccessReviewDecisionInput> AllDecisions =>
        [
            new(Reviewer, AccessReviewDecision.Keep, null),
            new(OperatorA, AccessReviewDecision.Keep, "  Still on the support rota.  "),
            new(OperatorB, AccessReviewDecision.Revoke, "Moved to another team."),
        ];

    [Fact]
    public void Records_reviewer_and_decisions()
    {
        var recorded = PlatformAccessReview.Record(Reviewer, true, ActiveOperators, AllDecisions, Reason, Now);

        Assert.True(recorded.IsSuccess, recorded.IsFailure ? recorded.Error.Message : null);
        var review = recorded.Value;
        Assert.Equal(Reviewer, review.ReviewedByUserId);
        Assert.Equal(Now, review.ReviewedAtUtc);
        Assert.Equal(Reason, review.Reason);
        Assert.Equal(PlatformTenant.Id, review.TenantId);
        Assert.Equal(2, review.KeepCount);
        Assert.Equal(1, review.RevokeCount);
        Assert.Equal(3, review.Decisions.Count);
        Assert.All(
            review.Decisions,
            decision =>
            {
                Assert.Equal(review.Id, decision.ReviewId);
                Assert.Equal(PlatformTenant.Id, decision.TenantId);
            }
        );
        var kept = Assert.Single(review.Decisions, decision => decision.UserId == OperatorA);
        Assert.Equal(AccessReviewDecision.Keep, kept.Decision);
        Assert.Equal("Still on the support rota.", kept.Note);
        var revoked = Assert.Single(review.Decisions, decision => decision.UserId == OperatorB);
        Assert.Equal(AccessReviewDecision.Revoke, revoked.Decision);
    }

    [Fact]
    public void Every_active_operator_needs_a_decision()
    {
        var recorded = PlatformAccessReview.Record(
            Reviewer,
            true,
            ActiveOperators,
            AllDecisions.Where(decision => decision.UserId != OperatorB).ToList(),
            Reason,
            Now
        );

        Assert.Equal(PlatformAccessReviewErrors.DecisionsIncomplete.Code, recorded.Error.Code);
    }

    [Fact]
    public void Rejects_decisions_for_someone_who_is_not_an_active_operator()
    {
        var recorded = PlatformAccessReview.Record(
            Reviewer,
            true,
            ActiveOperators,
            [.. AllDecisions, new(Guid.NewGuid(), AccessReviewDecision.Keep, null)],
            Reason,
            Now
        );

        Assert.Equal(PlatformAccessReviewErrors.UnknownOperator.Code, recorded.Error.Code);
    }

    [Fact]
    public void Rejects_two_decisions_for_the_same_operator()
    {
        var recorded = PlatformAccessReview.Record(
            Reviewer,
            true,
            ActiveOperators,
            [.. AllDecisions, new(OperatorA, AccessReviewDecision.Revoke, null)],
            Reason,
            Now
        );

        Assert.Equal(PlatformAccessReviewErrors.DuplicateDecision.Code, recorded.Error.Code);
    }

    [Fact]
    public void Requires_a_reviewer_with_the_permission()
    {
        var recorded = PlatformAccessReview.Record(Reviewer, false, ActiveOperators, AllDecisions, Reason, Now);

        Assert.Equal(PlatformAccessReviewErrors.ReviewerNotAllowed.Code, recorded.Error.Code);
    }

    [Fact]
    public void Requires_a_reason_and_valid_decisions()
    {
        Assert.Equal(
            "Platform.ReasonInvalid",
            PlatformAccessReview.Record(Reviewer, true, ActiveOperators, AllDecisions, "short", Now).Error.Code
        );
        Assert.Equal(
            PlatformAccessReviewErrors.InvalidDecision.Code,
            PlatformAccessReview
                .Record(
                    Reviewer,
                    true,
                    ActiveOperators,
                    [
                        new(Reviewer, AccessReviewDecision.Keep, null),
                        new(OperatorA, (AccessReviewDecision)99, null),
                        new(OperatorB, AccessReviewDecision.Keep, null),
                    ],
                    Reason,
                    Now
                )
                .Error.Code
        );
        Assert.Equal(
            PlatformAccessReviewErrors.NoteTooLong.Code,
            PlatformAccessReview
                .Record(
                    Reviewer,
                    true,
                    ActiveOperators,
                    [
                        new(Reviewer, AccessReviewDecision.Keep, null),
                        new(
                            OperatorA,
                            AccessReviewDecision.Keep,
                            new string('x', PlatformAccessReview.MaxNoteLength + 1)
                        ),
                        new(OperatorB, AccessReviewDecision.Keep, null),
                    ],
                    Reason,
                    Now
                )
                .Error.Code
        );
    }

    [Fact]
    public void Requires_at_least_one_active_operator()
    {
        var recorded = PlatformAccessReview.Record(Reviewer, true, [], [], Reason, Now);

        Assert.Equal(PlatformAccessReviewErrors.DecisionsRequired.Code, recorded.Error.Code);
    }
}
