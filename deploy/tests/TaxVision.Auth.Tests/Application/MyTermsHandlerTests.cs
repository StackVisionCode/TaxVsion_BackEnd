using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Application.Terms.Personal;
using TaxVision.Auth.Domain.Terms;
using TaxVision.Auth.Domain.Users;

namespace TaxVision.Auth.Tests.Application;

/// <summary>F0-18 (D-23): cada persona acepta su propio texto y queda la prueba; sin texto publicado no se pide nada.</summary>
public sealed class MyTermsHandlerTests
{
    private readonly Guid _tenantId = Guid.NewGuid();
    private readonly Guid _userId = Guid.NewGuid();
    private readonly Guid _sessionId = Guid.NewGuid();
    private readonly InMemoryUserTermsAcceptances _acceptances = new();
    private readonly InMemoryTermsVersions _versions = new();
    private readonly FakeAuthAuditWriter _audit = new();
    private readonly FakeUnitOfWork _unitOfWork = new();

    [Theory]
    [InlineData(UserActorType.TenantEmployee)]
    [InlineData(UserActorType.TenantAdmin)]
    [InlineData(UserActorType.CustomerPortal)]
    [InlineData(UserActorType.PlatformAdmin)]
    public async Task Without_a_published_text_nothing_is_asked(UserActorType actor)
    {
        _versions.Seed(TermsKind.TermsOfService, "2026-01");

        Assert.Equal(MyTermsStatusResponse.NothingToAccept, await StatusAsync(actor));
    }

    [Fact]
    public async Task The_staff_and_the_client_are_asked_for_their_own_text()
    {
        var staff = _versions.Seed(TermsKind.StaffTerms, "s-1");
        var portal = _versions.Seed(TermsKind.PortalTerms, "p-1");

        Assert.Equal(
            new MyTermsStatusResponse(false, TermsKind.StaffTerms, staff.Id, "s-1", null, null),
            await StatusAsync(UserActorType.TenantAdmin)
        );
        Assert.Equal(portal.Id, (await StatusAsync(UserActorType.CustomerPortal)).TermsVersionId);
        Assert.Equal(MyTermsStatusResponse.NothingToAccept, await StatusAsync(UserActorType.PlatformAdmin));
    }

    [Fact]
    public async Task Accepting_keeps_who_what_and_from_where_and_leaves_an_audit_line()
    {
        var version = _versions.Seed(TermsKind.StaffTerms, "s-1");

        var accepted = await AcceptAsync(version.Id);

        Assert.True(accepted.IsSuccess);
        var proof = Assert.Single(_acceptances.All);
        Assert.Equal(
            (_tenantId, _userId, UserActorType.TenantEmployee, TermsKind.StaffTerms, version.Id, "s-1"),
            (proof.TenantId, proof.UserId, proof.ActorType, proof.Kind, proof.TermsVersionId, proof.TermsVersion)
        );
        Assert.Equal((version.ContentHash, "en-US", _sessionId), (proof.ContentHash, proof.Locale, proof.SessionId));
        var log = Assert.Single(_audit.Logs);
        Assert.Equal(("user.terms_accepted", (Guid?)_userId, (Guid?)proof.Id), (log.Action, log.UserId, log.TargetId));
        Assert.Equal(1, _unitOfWork.SaveChangesCallCount);
        Assert.True((await StatusAsync(UserActorType.TenantEmployee)).Accepted);
    }

    [Fact]
    public async Task Accepting_twice_keeps_the_first_proof()
    {
        var version = _versions.Seed(TermsKind.StaffTerms, "s-1");

        var first = await AcceptAsync(version.Id);
        var second = await AcceptAsync(version.Id);

        Assert.Equal(first.Value.AcceptedAtUtc, second.Value.AcceptedAtUtc);
        Assert.Single(_acceptances.All);
    }

    [Fact]
    public async Task A_version_that_is_not_the_current_one_is_rejected()
    {
        var old = _versions.Seed(TermsKind.StaffTerms, "s-1", daysAgo: 10);
        _versions.Seed(TermsKind.StaffTerms, "s-2");
        var portal = _versions.Seed(TermsKind.PortalTerms, "p-1");

        foreach (var versionId in new[] { old.Id, portal.Id, Guid.NewGuid() })
            Assert.Equal("Terms.VersionChanged", (await AcceptAsync(versionId)).Error.Code);

        Assert.Empty(_acceptances.All);
    }

    [Fact]
    public async Task Only_a_version_that_requires_it_is_asked_again()
    {
        var first = _versions.Seed(TermsKind.StaffTerms, "s-1", daysAgo: 10);
        _acceptances.Seed(_tenantId, _userId, UserActorType.TenantEmployee, first);

        _versions.Seed(TermsKind.StaffTerms, "s-1b", daysAgo: 5, requiresReacceptance: false);
        Assert.True((await StatusAsync(UserActorType.TenantEmployee)).Accepted);

        _versions.Seed(TermsKind.StaffTerms, "s-2", daysAgo: 1);
        Assert.False((await StatusAsync(UserActorType.TenantEmployee)).Accepted);
    }

    [Theory]
    [InlineData(UserActorType.PlatformAdmin)]
    [InlineData(UserActorType.CustomerPortal)]
    public void Nobody_accepts_a_text_that_is_not_theirs(UserActorType actor)
    {
        var accepted = UserTermsAcceptance.Accept(
            _tenantId,
            _userId,
            actor,
            _versions.Seed(TermsKind.StaffTerms, "s-1"),
            new UserTermsEvidence(null, null, null, _sessionId),
            DateTime.UtcNow
        );

        Assert.Equal("Terms.NotYours", accepted.Error.Code);
    }

    [Theory]
    [InlineData(
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/143.0.0.0 Safari/537.36 Edg/143.0.0.0",
        "Edge on Windows"
    )]
    [InlineData(
        "Mozilla/5.0 (iPhone; CPU iPhone OS 19_0 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/19.0 Mobile/15E148 Safari/604.1",
        "Safari on iPhone"
    )]
    [InlineData("Mozilla/5.0 (Linux; Android 16) Chrome/143.0.0.0 Mobile Safari/537.36", "Chrome on Android")]
    [InlineData("curl/8.0", null)]
    [InlineData(null, null)]
    public void The_device_comes_from_what_the_server_sees(string? userAgent, string? device) =>
        Assert.Equal(device, DeviceDescription.From(userAgent));

    private Task<MyTermsStatusResponse> StatusAsync(UserActorType actor) =>
        GetMyTermsStatusHandler.Handle(
            new GetMyTermsStatusQuery(_tenantId, _userId, actor),
            _versions.Reader(_acceptances),
            CancellationToken.None
        );

    private Task<BuildingBlocks.Results.Result<TermsAcceptanceReceipt>> AcceptAsync(Guid versionId) =>
        AcceptMyTermsHandler.Handle(
            new AcceptMyTermsCommand(_tenantId, _userId, UserActorType.TenantEmployee, _sessionId, versionId),
            _acceptances,
            _versions,
            new AuthAuditTrail(_audit, new FakeRequestContext(), new FakeCorrelationContext()),
            _unitOfWork,
            CancellationToken.None
        );
}
