using System.Text;
using BuildingBlocks.Messaging.CloudStorageIntegrationEvents;
using BuildingBlocks.Results;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Platform;
using TaxVision.Auth.Application.Terms.Legal;
using TaxVision.Auth.Domain.Terms;
using TaxVision.Auth.Onboarding.Application.Abstractions;

namespace TaxVision.Auth.Tests.Application;

/// <summary>Legal Center (F9): borradores, historial y publicar desde un borrador.</summary>
public sealed class LegalCenterHandlerTests
{
    private static readonly string Hash = new('a', 64);
    private const string Reason = "Annual legal review of the terms";

    private sealed class Drafts : ITermsDraftRepository
    {
        public List<TermsDraft> All { get; } = [];
        public List<TermsDraft> Removed { get; } = [];

        public Task AddAsync(TermsDraft draft, CancellationToken ct = default)
        {
            All.Add(draft);
            return Task.CompletedTask;
        }

        public Task<TermsDraft?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
            Task.FromResult(All.FirstOrDefault(d => d.Id == id));

        public Task<IReadOnlyList<TermsDraft>> ListAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<TermsDraft>>(All);

        public void Remove(TermsDraft draft)
        {
            All.Remove(draft);
            Removed.Add(draft);
        }
    }

    private sealed class Versions : ITermsVersionRepository, ILegalCenterQueries
    {
        public Task<TermsVersion?> GetAcceptanceBaselineAsync(
            TermsKind kind,
            string locale,
            DateTime nowUtc,
            CancellationToken ct = default
        ) => GetCurrentAsync(kind, locale, nowUtc, ct);

        public List<TermsVersion> All { get; } = [];
        public Dictionary<Guid, int> Accepted { get; } = [];
        public int ActiveOffices { get; set; }

        public TermsVersion Seed(
            TermsKind kind,
            string version,
            string locale,
            DateTime from,
            string? markdown = null,
            DateTime? until = null
        )
        {
            var published = TermsVersion
                .Publish(kind, version, Guid.NewGuid(), Hash, locale, Guid.NewGuid(), from, until, null, true, markdown)
                .Value;
            All.Add(published);
            return published;
        }

        public Task AddAsync(TermsVersion version, CancellationToken ct = default)
        {
            All.Add(version);
            return Task.CompletedTask;
        }

        public Task<TermsVersion?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
            Task.FromResult(All.FirstOrDefault(v => v.Id == id));

        public Task<TermsVersion?> GetByContentFileIdAsync(Guid contentFileId, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task<TermsVersion?> GetCurrentAsync(
            TermsKind kind,
            string locale,
            DateTime nowUtc,
            CancellationToken ct = default
        ) => throw new NotImplementedException();

        public Task<IReadOnlyList<TermsVersion>> ListVersionsAsync(
            TermsKind? kind,
            string? locale,
            CancellationToken ct = default
        ) =>
            Task.FromResult<IReadOnlyList<TermsVersion>>(
                All.Where(v => kind is null || v.Kind == kind)
                    .Where(v => locale is null || v.Locale == locale)
                    .OrderByDescending(v => v.EffectiveFromUtc)
                    .ToList()
            );

        public Task<IReadOnlyDictionary<Guid, int>> AcceptedOfficeCountsAsync(
            IReadOnlyCollection<Guid> versionIds,
            CancellationToken ct = default
        ) =>
            Task.FromResult<IReadOnlyDictionary<Guid, int>>(
                Accepted.Where(pair => versionIds.Contains(pair.Key)).ToDictionary()
            );

        public Task<int> ActiveCustomerOfficeCountAsync(CancellationToken ct = default) =>
            Task.FromResult(ActiveOffices);

        public Task<bool> VersionExistsAsync(
            TermsKind kind,
            string locale,
            string version,
            CancellationToken ct = default
        ) => Task.FromResult(All.Any(v => v.Kind == kind && v.Locale == locale && v.Version == version));
    }

    private sealed class Storage : ITermsContentStorageClient
    {
        public byte[]? Uploaded { get; private set; }

        public Task<Result<StoredTermsContent>> UploadAsync(
            Guid fileId,
            byte[] content,
            string fileName,
            string contentType,
            CancellationToken ct = default
        )
        {
            Uploaded = content;
            return Task.FromResult(
                Result.Success(new StoredTermsContent(fileId, "taxvision-temp", $"auth/{fileId:N}/{fileName}"))
            );
        }

        public Task<Result<string>> DownloadTextAsync(Guid fileId, CancellationToken ct = default) =>
            throw new NotImplementedException();
    }

    private static TermsDraft Draft(Drafts drafts, string markdown = "# Terms\n\nUse it **well**.")
    {
        var draft = TermsDraft
            .Create(TermsKind.TermsOfService, "2026-12-05", "en-US", markdown, null, Guid.NewGuid(), DateTime.UtcNow)
            .Value;
        drafts.All.Add(draft);
        return draft;
    }

    private static Task<Result<TaxVision.Auth.Application.Terms.Versions.Commands.TermsVersionResponse>> Publish(
        PublishTermsDraftCommand command,
        Drafts drafts,
        Versions versions,
        Storage storage,
        FakeMessageBus bus,
        OrderedUnitOfWork unitOfWork
    ) =>
        PublishTermsDraftHandler.Handle(
            command,
            drafts,
            versions,
            versions,
            storage,
            unitOfWork,
            bus,
            new AvatarCorrelation(),
            CancellationToken.None
        );

    [Fact]
    public async Task PublishDraft_publishes_the_rendered_document_with_reason_and_removes_the_draft()
    {
        var drafts = new Drafts();
        var versions = new Versions();
        var storage = new Storage();
        var bus = new FakeMessageBus();
        var unitOfWork = new OrderedUnitOfWork(bus);
        var draft = Draft(drafts);

        var result = await Publish(
            new PublishTermsDraftCommand(
                draft.Id,
                draft.Revision,
                Reason,
                RequiresReacceptance: false,
                AuthOperatorStamps.OperatorId,
                AuthOperatorStamps.Operator
            ),
            drafts,
            versions,
            storage,
            bus,
            unitOfWork
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        var published = Assert.Single(versions.All);
        Assert.Equal("2026-12-05", published.Version);
        Assert.Equal(Reason, published.PublishedReason);
        Assert.False(published.RequiresReacceptance);
        Assert.Equal(draft.Markdown, published.SourceMarkdown);
        var html = Encoding.UTF8.GetString(storage.Uploaded!);
        Assert.Contains("<h1 id=\"terms\">Terms</h1>", html);
        Assert.Contains("<strong>well</strong>", html);
        Assert.Contains(draft, drafts.Removed);
        Assert.Equal(1, unitOfWork.Saves);
        Assert.Equal([0], unitOfWork.PublishedAtSave);
        var audit = AuthOperatorStamps.SingleAudit(bus.Published);
        Assert.Equal(AuthOperatorAudit.TermsVersionPublished, audit.Action);
        Assert.Equal(Reason, audit.Reason);
        Assert.Single(bus.Published.OfType<SaveFileRequestedIntegrationEvent>());
    }

    [Fact]
    public async Task PublishDraft_with_a_stale_revision_is_a_conflict_and_publishes_nothing()
    {
        var drafts = new Drafts();
        var versions = new Versions();
        var storage = new Storage();
        var bus = new FakeMessageBus();
        var draft = Draft(drafts);

        var result = await Publish(
            new PublishTermsDraftCommand(draft.Id, draft.Revision + 1, Reason, true, Guid.NewGuid()),
            drafts,
            versions,
            storage,
            bus,
            new OrderedUnitOfWork(bus)
        );

        Assert.Equal(LegalErrors.DraftConflict.Code, result.Error.Code);
        Assert.Null(storage.Uploaded);
        Assert.Empty(drafts.Removed);
    }

    [Theory]
    [InlineData("short", "Platform.ReasonInvalid", "# Terms")]
    [InlineData(Reason, "Legal.DocumentEmpty", "   \n  ")]
    public async Task PublishDraft_needs_a_reason_and_a_document(string reason, string code, string markdown)
    {
        var drafts = new Drafts();
        var versions = new Versions();
        var storage = new Storage();
        var bus = new FakeMessageBus();
        var draft = Draft(drafts, markdown);

        var result = await Publish(
            new PublishTermsDraftCommand(draft.Id, draft.Revision, reason, true, Guid.NewGuid()),
            drafts,
            versions,
            storage,
            bus,
            new OrderedUnitOfWork(bus)
        );

        Assert.Equal(code, result.Error.Code);
        Assert.Null(storage.Uploaded);
    }

    [Fact]
    public async Task PublishDraft_refuses_a_version_label_that_was_already_published()
    {
        var drafts = new Drafts();
        var versions = new Versions();
        versions.Seed(TermsKind.TermsOfService, "2026-12-05", "en-US", DateTime.UtcNow.AddDays(-1));
        var storage = new Storage();
        var bus = new FakeMessageBus();
        var draft = Draft(drafts);

        var result = await Publish(
            new PublishTermsDraftCommand(draft.Id, draft.Revision, Reason, true, Guid.NewGuid()),
            drafts,
            versions,
            storage,
            bus,
            new OrderedUnitOfWork(bus)
        );

        Assert.Equal(LegalErrors.VersionTaken.Code, result.Error.Code);
        Assert.Null(storage.Uploaded);
    }

    [Fact]
    public async Task CreateDraft_copies_the_source_of_a_published_version()
    {
        var drafts = new Drafts();
        var versions = new Versions();
        var source = versions.Seed(
            TermsKind.PrivacyPolicy,
            "2026-01-01",
            "es-US",
            DateTime.UtcNow.AddDays(-30),
            "# Privacidad"
        );
        var bus = new FakeMessageBus();
        var unitOfWork = new OrderedUnitOfWork(bus);

        var result = await CreateTermsDraftHandler.Handle(
            new CreateTermsDraftCommand(
                TermsKind.TermsOfService,
                "2026-12-05",
                "en-US",
                source.Id,
                AuthOperatorStamps.OperatorId,
                AuthOperatorStamps.Operator
            ),
            drafts,
            versions,
            unitOfWork,
            bus,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        Assert.Equal(TermsKind.PrivacyPolicy, result.Value.Kind);
        Assert.Equal("es-US", result.Value.Locale);
        Assert.Equal("# Privacidad", result.Value.Markdown);
        Assert.Equal(source.Id, result.Value.BasedOnVersionId);
        Assert.Single(drafts.All);
        Assert.Equal(1, unitOfWork.Saves);
        Assert.Equal([0], unitOfWork.PublishedAtSave);
        Assert.Equal(AuthOperatorAudit.TermsDraftCreated, AuthOperatorStamps.SingleAudit(bus.Published).Action);
    }

    [Fact]
    public async Task EditDraft_with_a_stale_revision_does_not_overwrite()
    {
        var drafts = new Drafts();
        var draft = Draft(drafts);
        var bus = new FakeMessageBus();
        var unitOfWork = new OrderedUnitOfWork(bus);

        var result = await EditTermsDraftHandler.Handle(
            new EditTermsDraftCommand(draft.Id, "2026-12-06", "# Other", draft.Revision + 1, Guid.NewGuid()),
            drafts,
            unitOfWork,
            bus,
            CancellationToken.None
        );

        Assert.Equal(LegalErrors.DraftConflict.Code, result.Error.Code);
        Assert.Equal("2026-12-05", draft.Version);
        Assert.Equal(0, unitOfWork.Saves);
        Assert.Empty(bus.Published);
    }

    [Fact]
    public async Task EditDraft_saves_then_records_the_operator_action()
    {
        var drafts = new Drafts();
        var draft = Draft(drafts);
        var bus = new FakeMessageBus();
        var unitOfWork = new OrderedUnitOfWork(bus);

        var result = await EditTermsDraftHandler.Handle(
            new EditTermsDraftCommand(
                draft.Id,
                "2026-12-06",
                "# Other",
                draft.Revision,
                AuthOperatorStamps.OperatorId,
                AuthOperatorStamps.Operator
            ),
            drafts,
            unitOfWork,
            bus,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        Assert.Equal("2026-12-06", draft.Version);
        Assert.Equal([0], unitOfWork.PublishedAtSave);
        var audit = AuthOperatorStamps.SingleAudit(bus.Published);
        Assert.Equal(AuthOperatorAudit.TermsDraftEdited, audit.Action);
        Assert.Equal(draft.Id.ToString(), audit.ResourceId);
    }

    [Fact]
    public async Task DiscardDraft_removes_it_then_records_the_operator_action()
    {
        var drafts = new Drafts();
        var draft = Draft(drafts);
        var bus = new FakeMessageBus();
        var unitOfWork = new OrderedUnitOfWork(bus);

        var result = await DiscardTermsDraftHandler.Handle(
            new DiscardTermsDraftCommand(draft.Id, AuthOperatorStamps.Operator),
            drafts,
            unitOfWork,
            bus,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        Assert.Contains(draft, drafts.Removed);
        Assert.Equal([0], unitOfWork.PublishedAtSave);
        Assert.Equal(AuthOperatorAudit.TermsDraftDiscarded, AuthOperatorStamps.SingleAudit(bus.Published).Action);
    }

    [Fact]
    public async Task ListVersions_marks_the_current_version_per_document_and_counts_acceptance()
    {
        var versions = new Versions { ActiveOffices = 12 };
        var old = versions.Seed(TermsKind.TermsOfService, "2026-01-01", "en-US", DateTime.UtcNow.AddDays(-60));
        var current = versions.Seed(TermsKind.TermsOfService, "2026-06-01", "en-US", DateTime.UtcNow.AddDays(-5));
        var spanish = versions.Seed(TermsKind.TermsOfService, "2026-01-01", "es-US", DateTime.UtcNow.AddDays(-60));
        versions.Accepted[old.Id] = 10;
        versions.Accepted[current.Id] = 4;
        var people = new InMemoryUserTermsAcceptances();
        var portal = versions.Seed(TermsKind.PortalTerms, "p-1", "en-US", DateTime.UtcNow.AddDays(-5));
        foreach (var _ in Enumerable.Range(0, 3))
            people.Seed(
                Guid.NewGuid(),
                Guid.NewGuid(),
                TaxVision.Auth.Domain.Users.UserActorType.CustomerPortal,
                portal
            );

        var response = await ListLegalVersionsHandler.Handle(
            new ListLegalVersionsQuery(),
            versions,
            people,
            CancellationToken.None
        );

        Assert.Equal(12, response.ActiveOffices);
        Assert.Equal(4, response.Versions.Count);
        Assert.Equal(3, response.Versions.Single(v => v.Id == portal.Id).AcceptedPeople);
        Assert.True(response.Versions.Single(v => v.Id == current.Id).IsCurrent);
        Assert.False(response.Versions.Single(v => v.Id == old.Id).IsCurrent);
        Assert.True(response.Versions.Single(v => v.Id == spanish.Id).IsCurrent);
        Assert.Equal(4, response.Versions.Single(v => v.Id == current.Id).AcceptedOffices);
        Assert.Equal(0, response.Versions.Single(v => v.Id == spanish.Id).AcceptedOffices);
    }
}
