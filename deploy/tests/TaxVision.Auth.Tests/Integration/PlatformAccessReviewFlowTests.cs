using BuildingBlocks.Authorization;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using TaxVision.Auth.Application.Platform.AccessReviews;
using TaxVision.Auth.Domain.Platform;
using TaxVision.Auth.Domain.Users;
using TaxVision.Auth.Infrastructure.Persistence;
using TaxVision.Auth.Infrastructure.Persistence.Repositories;
using TaxVision.Auth.Tests.Application;

namespace TaxVision.Auth.Tests.Integration;

/// <summary>
/// V2-F4-L05 contra SQL Server: la revisión cubre a todos los operadores activos de la base, se guarda con sus
/// decisiones en las dos tablas y se lee en el historial y en el detalle. Retirar no desactiva.
/// </summary>
[Collection(PlatformOperatorsCollection.Name)]
public sealed class PlatformAccessReviewFlowTests : IAsyncLifetime
{
    private const string Reason = "Quarterly access review, local integration test.";

    private readonly string _marker = $"rev{Guid.NewGuid():N}"[..14];
    private User _reviewer = null!;
    private User _revoked = null!;
    private Guid _reviewId;

    public async Task InitializeAsync()
    {
        _reviewer = Operator("Rosa");
        _revoked = Operator("Beto");
        await using var db = NewContext();
        db.Users.AddRange(_reviewer, _revoked);
        await db.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        // Solo datos de esta prueba en la base temporal.
        await using var db = NewContext();
        await db
            .PlatformAccessReviewDecisions.IgnoreQueryFilters()
            .Where(decision => decision.ReviewId == _reviewId)
            .ExecuteDeleteAsync();
        await db
            .PlatformAccessReviews.IgnoreQueryFilters()
            .Where(review => review.Id == _reviewId)
            .ExecuteDeleteAsync();
        var ids = new[] { _reviewer.Id, _revoked.Id };
        await db.Users.IgnoreQueryFilters().Where(user => ids.Contains(user.Id)).ExecuteDeleteAsync();
    }

    [Fact]
    public async Task Records_reviewer_and_decisions()
    {
        var bus = new FakeMessageBus();
        IReadOnlyList<Guid> active;
        await using (var db = NewContext())
        {
            var reviews = new PlatformAccessReviewRepository(db);
            active = await reviews.GetActiveOperatorIdsAsync(default);
            Assert.Contains(_reviewer.Id, active);
            Assert.Contains(_revoked.Id, active);

            var roles = new FixedPermissionsRoleRepository();
            roles.Codes[_reviewer.Id] = [PlatformPermissions.SecurityAccessReviewManage];
            var decisions = active
                .Select(id => new AccessReviewDecisionInput(
                    id,
                    id == _revoked.Id ? AccessReviewDecision.Revoke : AccessReviewDecision.Keep,
                    id == _revoked.Id ? "Left the support team." : null
                ))
                .ToList();
            var recorded = await RecordPlatformAccessReviewHandler.Handle(
                new RecordPlatformAccessReviewCommand(
                    _reviewer.Id,
                    decisions,
                    Reason,
                    new PlatformOperatorStamp(_reviewer.Id, "203.0.113.7", "trace-review")
                ),
                new UserRepository(db),
                roles,
                reviews,
                db,
                bus,
                CancellationToken.None
            );
            Assert.True(recorded.IsSuccess, recorded.IsFailure ? recorded.Error.Message : null);
            _reviewId = recorded.Value.Id;
        }

        await using (var db = NewContext())
        {
            var reviews = new PlatformAccessReviewRepository(db);
            var row = Assert.Single(
                await ListPlatformAccessReviewsHandler.Handle(new ListPlatformAccessReviewsQuery(), reviews, default),
                summary => summary.Id == _reviewId
            );
            Assert.Equal(_reviewer.Id, row.ReviewedByUserId);
            Assert.Equal((active.Count - 1, 1), (row.KeepCount, row.RevokeCount));

            var detail = await GetPlatformAccessReviewHandler.Handle(
                new GetPlatformAccessReviewQuery(_reviewId),
                reviews,
                default
            );
            Assert.Equal(active.Count, detail.Value.Decisions.Count);
            var revoked = Assert.Single(detail.Value.Decisions, decision => decision.UserId == _revoked.Id);
            Assert.Equal(("Revoke", "Left the support team."), (revoked.Decision, revoked.Note));
            Assert.Equal(Reason, detail.Value.Reason);
            Assert.True((await db.Users.IgnoreQueryFilters().SingleAsync(user => user.Id == _revoked.Id)).IsActive);
        }

        Assert.Single(bus.Published.OfType<PlatformOperatorActionRecordedIntegrationEvent>());
    }

    private User Operator(string name) =>
        User.Register(
            PlatformTenant.Id,
            name,
            _marker,
            $"{name.ToLowerInvariant()}.{_marker}@example.test",
            "hash",
            UserActorType.PlatformAdmin
        ).Value;

    private static AuthDbContext NewContext() =>
        new(
            new DbContextOptionsBuilder<AuthDbContext>().UseSqlServer(AuthIntegrationDatabase.ConnectionString).Options,
            new NoTenantContext()
        );

    private sealed class NoTenantContext : ITenantContext
    {
        public Guid TenantId => Guid.Empty;
        public bool HasTenant => false;

        public void SetTenant(Guid tenantId) { }
    }
}
