using Microsoft.Extensions.Options;
using TaxVision.CloudStorage.Application.Configuration;
using TaxVision.CloudStorage.Application.Sharing;
using TaxVision.CloudStorage.Domain.Files;
using TaxVision.CloudStorage.Domain.Folders;
using TaxVision.CloudStorage.Domain.Quotas;
using TaxVision.CloudStorage.Domain.Sharing;

namespace TaxVision.CloudStorage.Tests.Application;

/// <summary>La contraseña de un enlace se cambia por un pase temporal; solo el pase abre el archivo o la carpeta.</summary>
public sealed class UnlockPublicShareTests
{
    private const string Password = "right-password";
    private static readonly DateTime Now = new(2026, 12, 12, 15, 0, 0, DateTimeKind.Utc);

    private readonly Guid _tenantId = Guid.NewGuid();
    private readonly FakeShareLinkRepository _shares = new();
    private readonly Dictionary<string, ShareLink> _links = [];
    private readonly FakeFileObjectRepository _files = new();
    private readonly FakeStorageLimitRepository _limits = new();
    private readonly FakeStorageAuditRepository _audit = new();

    public UnlockPublicShareTests()
    {
        var limit = TenantStorageLimit.Create(_tenantId, "pro", 1000, 1000);
        limit.SetSharingPolicy(true, false, 7, 30, 8, 3, null);
        _limits.Seed(limit);
    }

    [Fact]
    public async Task The_right_password_gives_a_pass_that_opens_the_file_and_shows_its_name()
    {
        var token = SeedFile();

        Assert.Equal(ShareAccessOutcome.PasswordRequired, (await OpenAsync(token, null)).Outcome);
        Assert.Equal(ShareMetaOutcome.PasswordRequired, (await MetaAsync(token, null)).Outcome);

        var unlocked = await UnlockAsync(token, Password);

        Assert.Equal(ShareUnlockOutcome.Unlocked, unlocked.Outcome);
        Assert.Equal(Now.Add(SharePasswordPass.Lifetime), unlocked.ExpiresAtUtc);
        Assert.Equal(ShareAccessOutcome.Redirect, (await OpenAsync(token, unlocked.Pass)).Outcome);
        var meta = await MetaAsync(token, unlocked.Pass);
        Assert.Equal(ShareMetaOutcome.Available, meta.Outcome);
        Assert.NotNull(meta.FileName);
    }

    [Fact]
    public async Task The_password_itself_is_not_a_pass()
    {
        var token = SeedFile();

        Assert.Equal(ShareAccessOutcome.PasswordRequired, (await OpenAsync(token, Password)).Outcome);
    }

    [Fact]
    public async Task A_pass_stops_working_when_it_expires_is_changed_or_belongs_to_another_link()
    {
        var token = SeedFile();
        var other = SeedFile();
        var pass = (await UnlockAsync(token, Password)).Pass!;
        var signature = pass[(pass.IndexOf('.') + 1)..];
        var longer = new DateTimeOffset(Now.AddYears(1)).ToUnixTimeSeconds();

        Assert.Equal(ShareAccessOutcome.PasswordRequired, (await OpenAsync(other, pass)).Outcome);
        Assert.Equal(ShareAccessOutcome.PasswordRequired, (await OpenAsync(token, $"{longer}.{signature}")).Outcome);
        Assert.Equal(ShareAccessOutcome.PasswordRequired, (await OpenAsync(token, "nonsense")).Outcome);
        Assert.Equal(
            ShareAccessOutcome.PasswordRequired,
            (await OpenAsync(token, pass, Now.Add(SharePasswordPass.Lifetime))).Outcome
        );
    }

    [Fact]
    public async Task A_pass_never_outlives_the_link()
    {
        var token = SeedFile(expiresAtUtc: Now.AddHours(1));

        Assert.Equal(Now.AddHours(1), (await UnlockAsync(token, Password)).ExpiresAtUtc);
    }

    [Theory]
    [InlineData(ShareResourceType.File)]
    [InlineData(ShareResourceType.Folder)]
    public async Task The_link_locks_after_the_wrong_attempts_and_refuses_even_the_right_password(
        ShareResourceType resource
    )
    {
        var token = resource == ShareResourceType.File ? SeedFile() : Seed(Guid.NewGuid(), resource);

        var outcomes = new List<ShareUnlockOutcome>();
        foreach (var password in new[] { "nope-1", "nope-2", "nope-3", Password })
            outcomes.Add((await UnlockAsync(token, password)).Outcome);

        Assert.Equal(
            [
                ShareUnlockOutcome.WrongPassword,
                ShareUnlockOutcome.WrongPassword,
                ShareUnlockOutcome.PasswordLocked,
                ShareUnlockOutcome.PasswordLocked,
            ],
            outcomes
        );
        Assert.Equal(4, _audit.Logs.Count);
    }

    [Fact]
    public async Task A_protected_folder_opens_with_its_pass()
    {
        var folder = Folder
            .Create(
                Guid.NewGuid(),
                _tenantId,
                OwnerType.Tenant,
                null,
                null,
                FolderName.Create("Taxes").Value,
                null,
                Guid.NewGuid(),
                Now
            )
            .Value;
        var folders = new FakeFolderRepository();
        folders.Seed(folder);
        var token = Seed(folder.Id, ShareResourceType.Folder);

        var closed = await BrowseAsync(token, null, folders);
        var opened = await BrowseAsync(token, (await UnlockAsync(token, Password)).Pass, folders);

        Assert.Equal(PublicFolderOutcome.PasswordRequired, closed.Outcome);
        Assert.Equal(PublicFolderOutcome.Available, opened.Outcome);
    }

    [Fact]
    public async Task A_link_without_password_revoked_or_unknown_answers_the_same()
    {
        var open = Seed(Guid.NewGuid(), ShareResourceType.File, passwordHash: null);
        var revoked = SeedFile();
        _links[revoked].Revoke(Now);

        foreach (var token in new[] { open, revoked, "unknown" })
            Assert.Equal(ShareUnlockOutcome.NotFound, (await UnlockAsync(token, Password)).Outcome);
    }

    [Fact]
    public async Task An_external_recipient_puts_the_emailed_code_before_the_password()
    {
        var token = SeedFile(visibility: ShareVisibility.ExternalRecipients);
        _links[token].AddExternalRecipient("client@example.com");

        Assert.Equal(ShareUnlockOutcome.NotFound, (await UnlockAsync(token, Password, "client@example.com")).Outcome);
    }

    private string SeedFile(DateTime? expiresAtUtc = null, ShareVisibility visibility = ShareVisibility.Public)
    {
        var file = ShareFixtures.AvailableFile(_tenantId);
        _files.Seed(file);
        return Seed(file.Id, ShareResourceType.File, expiresAtUtc: expiresAtUtc, visibility: visibility);
    }

    private string Seed(
        Guid resourceId,
        ShareResourceType resource,
        string? passwordHash = "hashed:" + Password,
        DateTime? expiresAtUtc = null,
        ShareVisibility visibility = ShareVisibility.Public
    )
    {
        var (link, token) = ShareLink
            .Create(
                Guid.NewGuid(),
                _tenantId,
                resourceId,
                resource,
                visibility,
                SharePermission.View,
                passwordHash,
                expiresAtUtc,
                null,
                Guid.NewGuid(),
                Now
            )
            .Value;
        _shares.Seed(link);
        _links[token] = link;
        return token;
    }

    private Task<ShareUnlockResult> UnlockAsync(string token, string password, string? email = null) =>
        UnlockPublicShareHandler.Handle(
            new UnlockPublicShareCommand(token, password, email, null, "127.0.0.1", "test-agent"),
            _shares,
            new FakeShareLinkPasswordHasher(),
            _limits,
            new FakeStoragePlatformSettingsProvider(),
            _audit,
            new FakeSystemClock(Now),
            new FakeMessageBus(),
            new FakeUnitOfWork(),
            CancellationToken.None
        );

    private Task<ShareAccessResult> OpenAsync(string token, string? pass, DateTime? at = null) =>
        ResolvePublicShareHandler.Handle(
            new ResolvePublicShareQuery(token, pass, null, null, null, null),
            _shares,
            _files,
            new FakeFolderRepository(),
            new FakeObjectStorage(),
            _limits,
            new FakeStoragePlatformSettingsProvider(),
            new FakeStorageAuditRepository(),
            Options.Create(new CloudStorageOptions()),
            new FakeSystemClock(at ?? Now),
            new FakeMessageBus(),
            new FakeUnitOfWork(),
            CancellationToken.None
        );

    private Task<ShareMetaResult> MetaAsync(string token, string? pass) =>
        ResolvePublicShareMetaHandler.Handle(
            new ResolvePublicShareMetaQuery(token, null, null, null, pass),
            _shares,
            _files,
            new FakeFolderRepository(),
            _limits,
            new FakeSystemClock(Now),
            CancellationToken.None
        );

    private Task<PublicFolderContentsResult> BrowseAsync(string token, string? pass, FakeFolderRepository folders) =>
        ResolvePublicFolderContentsHandler.Handle(
            new ResolvePublicFolderContentsQuery(token, pass, null, null),
            _shares,
            _files,
            folders,
            _limits,
            new FakeSystemClock(Now),
            CancellationToken.None
        );
}
