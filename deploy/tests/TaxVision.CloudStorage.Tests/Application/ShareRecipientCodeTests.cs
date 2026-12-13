using BuildingBlocks.Messaging.ClientFormsIntegrationEvents;
using BuildingBlocks.Messaging.CloudStorageIntegrationEvents;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TaxVision.CloudStorage.Application.Configuration;
using TaxVision.CloudStorage.Application.Sharing;
using TaxVision.CloudStorage.Domain.Files;
using TaxVision.CloudStorage.Domain.Sharing;

namespace TaxVision.CloudStorage.Tests.Application;

/// <summary>
/// SP-06: el destinatario externo abre el enlace solo con el código de un solo uso que llega a su
/// correo. El código viaja cifrado y deja un pase temporal atado a ese correo.
/// </summary>
public sealed class ShareRecipientCodeTests
{
    private const string Recipient = "client@example.com";
    private static readonly DateTime Now = DateTime.UtcNow;

    private readonly Guid _tenantId = Guid.NewGuid();
    private readonly FakeShareLinkRepository _shares = new();
    private readonly FakeFileObjectRepository _files = new();
    private readonly FakeMessageBus _bus = new();
    private readonly RecordingCodec _codec = new();
    private readonly string _token;

    public ShareRecipientCodeTests()
    {
        var file = ShareFixtures.AvailableFile(_tenantId);
        _files.Seed(file);
        var (link, token) = ShareLink
            .Create(
                Guid.NewGuid(),
                _tenantId,
                file.Id,
                ShareResourceType.File,
                ShareVisibility.ExternalRecipients,
                SharePermission.View,
                null,
                null,
                null,
                Guid.NewGuid(),
                Now
            )
            .Value;
        link.AddExternalRecipient(Recipient);
        _shares.Seed(link);
        _token = token;
    }

    [Fact]
    public async Task A_listed_recipient_gets_a_sealed_code_and_anyone_else_gets_nothing()
    {
        await RequestAsync("stranger@example.com", Now);
        Assert.Empty(_bus.Published);

        await RequestAsync(Recipient, Now);

        var sent = Assert.IsType<ShareRecipientCodeRequestedIntegrationEvent>(Assert.Single(_bus.Published));
        Assert.Equal(ShareRecipientCodeSchemas.Code, sent.Payload.Schema);
        Assert.Equal(_tenantId, sent.TenantId);
        var content = Assert.IsType<ShareRecipientCodePayload>(_codec.LastContent);
        Assert.Equal(Recipient, content.Email);
        Assert.Matches("^[0-9]{6}$", content.Code);
        Assert.Equal(ShareRecipientCodeSchemas.Binding(_tenantId, sent.ChallengeId), _codec.LastBinding);
    }

    [Fact]
    public async Task A_second_code_waits_a_moment()
    {
        await RequestAsync(Recipient, Now);
        await RequestAsync(Recipient, Now.AddSeconds(5));
        Assert.Single(_bus.Published);

        await RequestAsync(Recipient, Now.AddSeconds(31));
        Assert.Equal(2, _bus.Published.Count);
    }

    [Fact]
    public async Task The_right_code_gives_a_pass_that_opens_the_link_and_is_single_use()
    {
        await RequestAsync(Recipient, Now);
        var code = ((ShareRecipientCodePayload)_codec.LastContent!).Code;

        var pass = await VerifyAsync(Recipient, code, Now.AddMinutes(1));

        Assert.True(pass.IsSuccess);
        Assert.Equal(ShareMetaOutcome.RecipientCodeRequired, (await MetaAsync(Recipient, null)).Outcome);
        Assert.Equal(ShareMetaOutcome.Available, (await MetaAsync(Recipient, pass.Value.Grant)).Outcome);
        Assert.Equal(ShareAccessOutcome.Redirect, (await OpenAsync(Recipient, pass.Value.Grant)).Outcome);
        // El pase es de ese correo: con otro no abre.
        Assert.Equal(ShareAccessOutcome.Denied, (await OpenAsync("other@example.com", pass.Value.Grant)).Outcome);
        // El código ya se gastó.
        Assert.Equal(ShareErrors.RecipientCodeInvalid, (await VerifyAsync(Recipient, code, Now.AddMinutes(2))).Error);
    }

    [Fact]
    public async Task Five_wrong_codes_lock_the_recipient_for_a_while()
    {
        await RequestAsync(Recipient, Now);
        var code = ((ShareRecipientCodePayload)_codec.LastContent!).Code;
        var wrong = code == "000000" ? "111111" : "000000";

        for (var attempt = 1; attempt < ShareRecipientSecret.MaxAttempts; attempt++)
            Assert.Equal(ShareErrors.RecipientCodeInvalid, (await VerifyAsync(Recipient, wrong, Now)).Error);
        Assert.Equal(ShareErrors.RecipientCodeLocked, (await VerifyAsync(Recipient, wrong, Now)).Error);

        Assert.Equal(ShareErrors.RecipientCodeLocked, (await VerifyAsync(Recipient, code, Now)).Error);
        // Mientras dura el bloqueo tampoco sale otro código.
        await RequestAsync(Recipient, Now.AddMinutes(5));
        Assert.Single(_bus.Published);
    }

    [Fact]
    public async Task An_expired_code_does_not_open_anything()
    {
        await RequestAsync(Recipient, Now);
        var code = ((ShareRecipientCodePayload)_codec.LastContent!).Code;

        var late = await VerifyAsync(Recipient, code, Now.Add(ShareRecipientSecret.CodeLifetime).AddSeconds(1));

        Assert.Equal(ShareErrors.RecipientCodeInvalid, late.Error);
    }

    private Task RequestAsync(string email, DateTime at) =>
        RequestShareRecipientCodeHandler.Handle(
            new RequestShareRecipientCodeCommand(_token, email, "en"),
            _shares,
            new FakeStorageLimitRepository(),
            _codec,
            new FakeSystemClock(at),
            new FakeUnitOfWork(),
            _bus,
            NullLogger<RequestShareRecipientCodeCommand>.Instance,
            CancellationToken.None
        );

    private Task<BuildingBlocks.Results.Result<ShareRecipientGrantResponse>> VerifyAsync(
        string email,
        string code,
        DateTime at
    ) =>
        VerifyShareRecipientCodeHandler.Handle(
            new VerifyShareRecipientCodeCommand(_token, email, code),
            _shares,
            new FakeStorageLimitRepository(),
            new FakeSystemClock(at),
            new FakeUnitOfWork(),
            CancellationToken.None
        );

    private Task<ShareMetaResult> MetaAsync(string email, string? grant) =>
        ResolvePublicShareMetaHandler.Handle(
            new ResolvePublicShareMetaQuery(_token, email, null, grant),
            _shares,
            _files,
            new FakeFolderRepository(),
            new FakeStorageLimitRepository(),
            new FakeSystemClock(Now.AddMinutes(1)),
            CancellationToken.None
        );

    private Task<ShareAccessResult> OpenAsync(string email, string? grant) =>
        ResolvePublicShareHandler.Handle(
            new ResolvePublicShareQuery(_token, null, email, null, "127.0.0.1", "test-agent", grant),
            _shares,
            _files,
            new FakeFolderRepository(),
            new FakeObjectStorage(),
            new FakeStorageLimitRepository(),
            new FakeStoragePlatformSettingsProvider(),
            new FakeStorageAuditRepository(),
            Options.Create(new CloudStorageOptions()),
            new FakeSystemClock(Now.AddMinutes(1)),
            new FakeMessageBus(),
            new FakeUnitOfWork(),
            CancellationToken.None
        );

    private sealed class RecordingCodec : IProtectedPayloadCodec
    {
        public object? LastContent { get; private set; }
        public ProtectedPayloadBinding? LastBinding { get; private set; }

        public ProtectedPayload Protect<T>(string schema, ProtectedPayloadBinding binding, T content)
        {
            LastContent = content;
            LastBinding = binding;
            return new ProtectedPayload
            {
                Cipher = "sealed",
                KeyVersion = 1,
                Schema = schema,
            };
        }

        public T Unprotect<T>(
            ProtectedPayload payload,
            string expectedSchema,
            ProtectedPayloadBinding expectedBinding
        ) => throw new NotSupportedException();
    }
}

internal static class ShareFixtures
{
    public static FileObject AvailableFile(Guid tenantId)
    {
        var key = ObjectKey.Create($"tenants/{tenantId:N}/tenant/documents/2025/{Guid.NewGuid():N}.pdf").Value;
        var file = FileObject
            .Register(
                Guid.NewGuid(),
                tenantId,
                OwnerType.Tenant,
                null,
                FolderType.Documents,
                2025,
                key,
                "return.pdf",
                "application/pdf",
                10,
                Guid.NewGuid(),
                DateTime.UtcNow,
                DateTime.UtcNow.AddHours(24)
            )
            .Value;
        file.MarkPendingScan(DateTime.UtcNow);
        file.MarkScanning();
        file.MarkAvailable(ChecksumSha256.Create(new string('a', 64)).Value, "application/pdf", DateTime.UtcNow);
        return file;
    }
}
