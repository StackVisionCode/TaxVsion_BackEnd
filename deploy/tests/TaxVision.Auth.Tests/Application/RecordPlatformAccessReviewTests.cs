using BuildingBlocks.Authorization;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Platform.AccessReviews;
using TaxVision.Auth.Domain.Platform;
using TaxVision.Auth.Domain.Users;
using TaxVision.Auth.Tests.Domain;

namespace TaxVision.Auth.Tests.Application;

/// <summary>
/// V2-F4-L05: el caso de uso lee los operadores activos, exige el permiso al revisor por sus roles, guarda la revisión
/// y publica la auditoría con el sello del operador después de guardar. Retirar no desactiva a nadie.
/// </summary>
public sealed class RecordPlatformAccessReviewTests
{
    private readonly FakeMessageBus _bus = new();
    private readonly InMemoryUserRepository _users = new();
    private readonly FixedPermissionsRoleRepository _roles = new();
    private readonly InMemoryPlatformAccessReviewRepository _reviews = new();
    private readonly OrderedUnitOfWork _unitOfWork;

    public RecordPlatformAccessReviewTests()
    {
        _unitOfWork = new OrderedUnitOfWork(_bus);
        foreach (var (id, name) in Operators)
            _users.Add(Operator(id, name));
        _reviews.ActiveOperatorIds.AddRange(PlatformAccessReviewTests.ActiveOperators);
        _roles.Codes[PlatformAccessReviewTests.Reviewer] = [PlatformPermissions.SecurityAccessReviewManage];
    }

    [Fact]
    public async Task Records_the_review_and_audits_after_saving()
    {
        var result = await RecordAsync(PlatformAccessReviewTests.AllDecisions);

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        var review = Assert.Single(_reviews.Reviews);
        Assert.Equal(review.Id, result.Value.Id);
        Assert.Equal(review.ReviewedAtUtc, result.Value.ReviewedAtUtc);
        Assert.Equal(PlatformAccessReviewTests.Reviewer, review.ReviewedByUserId);

        // Guarda antes de publicar la auditoría.
        Assert.Equal([0], _unitOfWork.PublishedAtSave);
        var audit = AuthOperatorStamps.SingleAudit(_bus.Published);
        Assert.Equal(PlatformAccessReviewAudit.Recorded, audit.Action);
        Assert.Equal(PlatformAccessReviewAudit.Resource, audit.ResourceType);
        Assert.Equal(review.Id.ToString(), audit.ResourceId);
        Assert.Equal(PlatformAccessReviewTests.Reason, audit.Reason);
        Assert.Contains("\"revokeCount\":1", audit.AfterJson);
        // Las notas son texto libre: no viajan en la auditoría.
        Assert.DoesNotContain("Moved to another team", audit.AfterJson);
    }

    [Fact]
    public async Task Revoke_only_leaves_a_record()
    {
        var result = await RecordAsync(PlatformAccessReviewTests.AllDecisions);

        Assert.True(result.IsSuccess);
        var revoked = await _users.GetByIdAsync(PlatformAccessReviewTests.OperatorB);
        Assert.True(revoked!.IsActive);
    }

    [Fact]
    public async Task Rejects_a_reviewer_without_the_permission()
    {
        _roles.Codes[PlatformAccessReviewTests.Reviewer] = [PlatformPermissions.AuditRead];

        var result = await RecordAsync(PlatformAccessReviewTests.AllDecisions);

        Assert.Equal(PlatformAccessReviewErrors.ReviewerNotAllowed.Code, result.Error.Code);
        AssertNothingSaved();
    }

    [Fact]
    public async Task A_missing_operator_saves_nothing()
    {
        var result = await RecordAsync(
            PlatformAccessReviewTests
                .AllDecisions.Where(decision => decision.UserId != PlatformAccessReviewTests.OperatorA)
                .ToList()
        );

        Assert.Equal(PlatformAccessReviewErrors.DecisionsIncomplete.Code, result.Error.Code);
        AssertNothingSaved();
    }

    [Fact]
    public async Task Lists_the_history_and_the_detail()
    {
        var recorded = await RecordAsync(PlatformAccessReviewTests.AllDecisions);

        var history = await ListPlatformAccessReviewsHandler.Handle(
            new ListPlatformAccessReviewsQuery(),
            _reviews,
            CancellationToken.None
        );
        var detail = await GetPlatformAccessReviewHandler.Handle(
            new GetPlatformAccessReviewQuery(recorded.Value.Id),
            _reviews,
            CancellationToken.None
        );
        var missing = await GetPlatformAccessReviewHandler.Handle(
            new GetPlatformAccessReviewQuery(Guid.NewGuid()),
            _reviews,
            CancellationToken.None
        );

        var row = Assert.Single(history);
        Assert.Equal(
            (recorded.Value.Id, PlatformAccessReviewTests.Reviewer, 2, 1),
            (row.Id, row.ReviewedByUserId, row.KeepCount, row.RevokeCount)
        );
        Assert.True(detail.IsSuccess);
        Assert.Equal(3, detail.Value.Decisions.Count);
        Assert.Equal(PlatformAccessReviewTests.Reason, detail.Value.Reason);
        Assert.Equal(
            "Revoke",
            detail.Value.Decisions.Single(d => d.UserId == PlatformAccessReviewTests.OperatorB).Decision
        );
        Assert.Equal(PlatformAccessReviewErrors.NotFound.Code, missing.Error.Code);
    }

    private void AssertNothingSaved()
    {
        Assert.Empty(_reviews.Reviews);
        Assert.Equal(0, _unitOfWork.Saves);
        Assert.Empty(_bus.Published);
    }

    private Task<Result<PlatformAccessReviewRecordedResponse>> RecordAsync(
        IReadOnlyList<AccessReviewDecisionInput> decisions
    ) =>
        RecordPlatformAccessReviewHandler.Handle(
            new RecordPlatformAccessReviewCommand(
                PlatformAccessReviewTests.Reviewer,
                decisions,
                PlatformAccessReviewTests.Reason,
                new PlatformOperatorStamp(PlatformAccessReviewTests.Reviewer, "203.0.113.7", "trace-review")
            ),
            _users,
            _roles,
            _reviews,
            _unitOfWork,
            _bus,
            CancellationToken.None
        );

    private static readonly (Guid Id, string Name)[] Operators =
    [
        (PlatformAccessReviewTests.Reviewer, "rosa"),
        (PlatformAccessReviewTests.OperatorA, "ana"),
        (PlatformAccessReviewTests.OperatorB, "beto"),
    ];

    private static User Operator(Guid id, string name)
    {
        var user = User.Register(
            PlatformTenant.Id,
            name,
            "Operator",
            $"{name}@taxoffix.test",
            "hash",
            UserActorType.PlatformAdmin
        ).Value;
        typeof(User).GetProperty(nameof(User.Id))!.SetValue(user, id);
        return user;
    }
}

/// <summary>Revisiones en memoria; como la de SQL, sin borrado.</summary>
internal sealed class InMemoryPlatformAccessReviewRepository : IPlatformAccessReviewRepository
{
    public List<PlatformAccessReview> Reviews { get; } = [];
    public List<Guid> ActiveOperatorIds { get; } = [];

    public Task<PlatformAccessReview?> GetAsync(Guid id, CancellationToken ct) =>
        Task.FromResult(Reviews.FirstOrDefault(review => review.Id == id));

    public Task<IReadOnlyList<PlatformAccessReview>> ListAsync(CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<PlatformAccessReview>>(
            Reviews.OrderByDescending(review => review.ReviewedAtUtc).ToList()
        );

    public Task<IReadOnlyList<Guid>> GetActiveOperatorIdsAsync(CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<Guid>>(ActiveOperatorIds);

    public Task AddAsync(PlatformAccessReview review, CancellationToken ct)
    {
        Reviews.Add(review);
        return Task.CompletedTask;
    }
}
