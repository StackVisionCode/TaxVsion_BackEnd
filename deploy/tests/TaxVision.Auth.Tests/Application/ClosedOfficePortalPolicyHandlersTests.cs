using BuildingBlocks.Results;
using TaxVision.Auth.Application.Tenants.ClosedOfficePortal;
using TaxVision.Auth.Domain.Audit;
using TaxVision.Auth.Domain.Tenants;

namespace TaxVision.Auth.Tests.Application;

/// <summary>CP-09 (D-91): la consola lee y cambia los días de descarga del portal tras el cierre.</summary>
public sealed class ClosedOfficePortalPolicyHandlersTests
{
    private static readonly Guid Admin = Guid.NewGuid();

    [Fact]
    public async Task Without_a_saved_policy_the_default_is_returned_with_its_range()
    {
        var result = await GetClosedOfficePortalPolicyHandler.Handle(
            new GetClosedOfficePortalPolicyQuery(),
            new Policies(),
            CancellationToken.None
        );

        Assert.Equal(30, result.Value.DownloadDays);
        Assert.Equal(ClosedOfficePortalPolicy.MinDownloadDays, result.Value.MinDownloadDays);
        Assert.Equal(ClosedOfficePortalPolicy.MaxDownloadDays, result.Value.MaxDownloadDays);
    }

    [Fact]
    public async Task Updating_saves_the_days_with_their_audit()
    {
        var world = new World();

        var result = await world.UpdateAsync(45, "Más tiempo para descargar");

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        Assert.Equal(45, Assert.Single(world.Policies.Added).DownloadDays);
        Assert.Equal(1, world.UnitOfWork.SaveChangesCallCount);
        var log = Assert.Single(world.Audit.Logs);
        Assert.Equal(AuthAuditAction.ClosedOfficePortalPolicyUpdated, log.Action);
        Assert.Contains("\"reason\":\"Más tiempo para descargar\"", log.DetailsJson);
        Assert.Contains("\"downloadDays\":45", log.DetailsJson);
    }

    [Fact]
    public async Task Invalid_days_save_nothing()
    {
        var world = new World();

        var result = await world.UpdateAsync(3, "r");

        Assert.Equal("ClosedOfficePortalPolicy.OutOfRange", result.Error.Code);
        Assert.Equal(0, world.UnitOfWork.SaveChangesCallCount);
        Assert.Empty(world.Audit.Logs);
    }

    private sealed class World
    {
        public Policies Policies { get; } = new();
        public FakeAuthAuditWriter Audit { get; } = new();
        public FakeUnitOfWork UnitOfWork { get; } = new();

        public Task<Result<ClosedOfficePortalPolicyView>> UpdateAsync(int days, string reason) =>
            UpdateClosedOfficePortalPolicyHandler.Handle(
                new UpdateClosedOfficePortalPolicyCommand(days, reason, Admin),
                Policies,
                Audit,
                new FakeRequestContext(),
                new FakeCorrelationContext(),
                UnitOfWork,
                new FakeMessageBus(),
                CancellationToken.None
            );
    }

    private sealed class Policies : IClosedOfficePortalPolicyRepository
    {
        public ClosedOfficePortalPolicy? Current { get; private set; }
        public List<ClosedOfficePortalPolicy> Added { get; } = [];

        public Task<ClosedOfficePortalPolicy?> GetAsync(CancellationToken ct = default) => Task.FromResult(Current);

        public Task AddAsync(ClosedOfficePortalPolicy policy, CancellationToken ct = default)
        {
            Added.Add(policy);
            Current = policy;
            return Task.CompletedTask;
        }
    }
}
