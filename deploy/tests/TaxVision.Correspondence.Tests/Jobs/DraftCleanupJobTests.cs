using BuildingBlocks.Common;
using BuildingBlocks.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TaxVision.Correspondence.Application.Abstractions;
using TaxVision.Correspondence.Domain.Compose;
using TaxVision.Correspondence.Infrastructure.Jobs;
using TaxVision.Correspondence.Tests.Compose;
using TaxVision.Correspondence.Tests.Projections;

namespace TaxVision.Correspondence.Tests.Jobs;

// CP-02 (D-11): la purga de borradores nace encendida y en simulación.
public sealed class DraftCleanupJobTests
{
    [Fact]
    public void Defaults_are_enabled_and_dry_run()
    {
        var options = new DraftCleanupOptions();

        Assert.True(options.Enabled);
        Assert.True(options.DryRun);
    }

    [Fact]
    public async Task Dry_run_counts_but_does_not_discard()
    {
        var (job, repo, uow) = Build(dryRun: true);
        var draft = await AddAbandonedDraftAsync(repo);

        await job.RunOnceAsync(CancellationToken.None);

        Assert.Equal(DraftStatus.Draft, draft.Status);
        Assert.Equal(0, uow.SaveChangesCallCount);
    }

    [Fact]
    public async Task Real_run_discards_abandoned_drafts()
    {
        var (job, repo, _) = Build(dryRun: false);
        var draft = await AddAbandonedDraftAsync(repo);

        await job.RunOnceAsync(CancellationToken.None);

        Assert.Equal(DraftStatus.Discarded, draft.Status);
    }

    private static async Task<Draft> AddAbandonedDraftAsync(FakeDraftRepository repo)
    {
        var draft = Draft.CreateNew(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()).Value;
        await repo.AddAsync(draft);
        return draft;
    }

    private static (DraftCleanupJob Job, FakeDraftRepository Repo, FakeUnitOfWork Uow) Build(bool dryRun)
    {
        var repo = new FakeDraftRepository();
        var uow = new FakeUnitOfWork();
        var services = new ServiceCollection();
        services.AddSingleton<IDraftRepository>(repo);
        services.AddSingleton<IUnitOfWork>(uow);
        services.AddSingleton<ICorrelationContext, FakeCorrelationContext>();
        // Plazo negativo: el corte queda en el futuro y el borrador recién creado cuenta como abandonado.
        services.AddSingleton(
            Options.Create(
                new DraftCleanupOptions
                {
                    Enabled = true,
                    DryRun = dryRun,
                    AbandonedAfterDays = -1,
                }
            )
        );
        var job = new DraftCleanupJob(services.BuildServiceProvider(), NullLogger<DraftCleanupJob>.Instance);
        return (job, repo, uow);
    }
}
