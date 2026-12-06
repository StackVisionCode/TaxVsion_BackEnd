using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using TaxVision.Auth.Application.Operators.BreakGlass;
using TaxVision.Auth.Application.Operators.Commands;
using TaxVision.Auth.Domain.Users;

namespace TaxVision.Auth.Tests.Application;

/// <summary>SEC-04 (DV2-05): otra persona revisa la cuenta de emergencia, con motivo y registro del operador.</summary>
public sealed class BreakGlassReviewTests
{
    private const string Reason = "Checked the incident timeline and the actions";

    private readonly AccountSessionFixture _world = new(UserActorType.PlatformAdmin);
    private readonly FakeMessageBus _bus = new();
    private readonly User _account;

    public BreakGlassReviewTests()
    {
        _account = User.RegisterBreakGlass(
            "Rescue",
            "Account",
            "rescue@example.com",
            "hashed:secret",
            DateTime.UtcNow.AddHours(-1),
            User.BreakGlassMaxLifetime
        ).Value;
        _world.Users.Add(_account);
    }

    [Fact]
    public async Task Reviewer_must_differ_from_account()
    {
        var result = await ReviewAsync(_account.Id, reviewerId: _account.Id);

        Assert.Equal(BreakGlassErrors.ReviewerMustDiffer.Code, result.Error.Code);
        Assert.Null(_account.BreakGlassReviewedAtUtc);
        Assert.Empty(_bus.Published);
    }

    [Fact]
    public async Task Records_review_and_operator_audit()
    {
        var result = await ReviewAsync(_account.Id, _world.Admin.Id);

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        Assert.Equal(_world.Admin.Id, _account.BreakGlassReviewedByUserId);
        Assert.NotNull(_account.BreakGlassReviewedAtUtc);
        var audit = Assert.Single(_bus.Published.OfType<PlatformOperatorActionRecordedIntegrationEvent>());
        Assert.Equal(BreakGlassNotices.ReviewedAction, audit.Action);
        Assert.Equal(_world.Admin.Id, audit.OperatorUserId);
        Assert.Equal(_account.Id.ToString(), audit.ResourceId);
        Assert.Equal(Reason, audit.Reason);
    }

    [Fact]
    public async Task A_second_review_is_rejected()
    {
        Assert.True((await ReviewAsync(_account.Id, _world.Admin.Id)).IsSuccess);

        var again = await ReviewAsync(_account.Id, _world.Admin.Id);

        Assert.Equal(BreakGlassErrors.AlreadyReviewed.Code, again.Error.Code);
    }

    [Fact]
    public async Task A_normal_operator_has_nothing_to_review()
    {
        var normal = User.Register(
            PlatformTenant.Id,
            "Carlos",
            "Diaz",
            "carlos@example.com",
            "hashed:secret",
            UserActorType.PlatformAdmin
        ).Value;
        _world.Users.Add(normal);

        var result = await ReviewAsync(normal.Id, _world.Admin.Id);

        Assert.Equal(BreakGlassErrors.NotBreakGlass.Code, result.Error.Code);
    }

    [Fact]
    public async Task Review_requires_a_reason()
    {
        var result = await ReviewAsync(_account.Id, _world.Admin.Id, reason: "short");

        Assert.Equal("Platform.ReasonInvalid", result.Error.Code);
        Assert.Null(_account.BreakGlassReviewedAtUtc);
    }

    private Task<Result> ReviewAsync(Guid accountId, Guid reviewerId, string? reason = Reason) =>
        ReviewBreakGlassAccountHandler.Handle(
            new ReviewBreakGlassAccountCommand(
                accountId,
                reviewerId,
                reason,
                new PlatformOperatorStamp(reviewerId, "203.0.113.7", "corr-1")
            ),
            _world.Users,
            _world.UnitOfWork,
            _bus,
            CancellationToken.None
        );
}
