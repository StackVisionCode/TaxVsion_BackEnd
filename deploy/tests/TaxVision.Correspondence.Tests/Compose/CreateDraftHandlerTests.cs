using TaxVision.Correspondence.Application.Compose;
using TaxVision.Correspondence.Domain.Compose;
using TaxVision.Correspondence.Tests.Projections;

namespace TaxVision.Correspondence.Tests.Compose;

public sealed class CreateDraftHandlerTests
{
    [Fact]
    public async Task Handle_WithValidIds_CreatesAndPersistsANewDraft_AndReturnsItsId()
    {
        var tenantId = Guid.NewGuid();
        var customerId = Guid.NewGuid();
        var accountId = Guid.NewGuid();
        var drafts = new FakeDraftRepository();
        var unitOfWork = new FakeUnitOfWork();

        var result = await CreateDraftHandler.Handle(
            new CreateDraftCommand(tenantId, customerId, accountId, Guid.NewGuid()),
            drafts,
            unitOfWork,
            new TaxVision.Correspondence.Tests.Ingest.FakeEmailThreadRepository(),
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        Assert.NotEqual(Guid.Empty, result.Value);

        var persisted = Assert.Single(drafts.All);
        Assert.Equal(result.Value, persisted.Id);
        Assert.Equal(tenantId, persisted.TenantId);
        Assert.Equal(customerId, persisted.CustomerId);
        Assert.Equal(accountId, persisted.AccountId);
        Assert.Equal(DraftStatus.Draft, persisted.Status);
        Assert.Null(persisted.ReplyContext);
        Assert.Equal(1, unitOfWork.SaveChangesCallCount);
    }

    [Fact]
    public async Task Handle_WithoutCustomer_PersistsADraftNotFiledUnderAnyClient()
    {
        var drafts = new FakeDraftRepository();

        var result = await CreateDraftHandler.Handle(
            new CreateDraftCommand(Guid.NewGuid(), null, Guid.NewGuid(), Guid.NewGuid()),
            drafts,
            new FakeUnitOfWork(),
            new TaxVision.Correspondence.Tests.Ingest.FakeEmailThreadRepository(),
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        Assert.Null(Assert.Single(drafts.All).CustomerId);
    }

    [Fact]
    public async Task Handle_WithEmptyCustomerId_FailsAndDoesNotPersist()
    {
        var drafts = new FakeDraftRepository();
        var unitOfWork = new FakeUnitOfWork();

        var result = await CreateDraftHandler.Handle(
            new CreateDraftCommand(Guid.NewGuid(), Guid.Empty, Guid.NewGuid(), Guid.NewGuid()),
            drafts,
            unitOfWork,
            new TaxVision.Correspondence.Tests.Ingest.FakeEmailThreadRepository(),
            CancellationToken.None
        );

        Assert.True(result.IsFailure);
        Assert.Equal("Draft.CustomerIdInvalid", result.Error.Code);
        Assert.Empty(drafts.All);
        Assert.Equal(0, unitOfWork.SaveChangesCallCount);
    }

    // CN-03: sin customers.view_all, solo se redacta para un cliente asignado.
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task Handle_ForACustomer_RequiresTheAssignment(bool assigned, bool expectedSuccess)
    {
        var actor = Guid.NewGuid();
        var customerId = Guid.NewGuid();
        var drafts = new FakeDraftRepository();
        var threads = new TaxVision.Correspondence.Tests.Ingest.FakeEmailThreadRepository();
        if (assigned)
            threads.Assignments.Add((actor, customerId));

        var result = await CreateDraftHandler.Handle(
            new CreateDraftCommand(Guid.NewGuid(), customerId, Guid.NewGuid(), actor, RestrictToUserId: actor),
            drafts,
            new FakeUnitOfWork(),
            threads,
            CancellationToken.None
        );

        Assert.Equal(expectedSuccess, result.IsSuccess);
        if (!expectedSuccess)
        {
            Assert.Equal("Draft.CustomerNotVisible", result.Error.Code);
            Assert.Empty(drafts.All);
        }
    }
}
