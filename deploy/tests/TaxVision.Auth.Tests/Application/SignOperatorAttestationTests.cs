using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Results;
using Microsoft.Extensions.Options;
using TaxVision.Auth.Application.Platform.Attestations;
using TaxVision.Auth.Domain.Platform;
using TaxVision.Auth.Domain.RefreshTokens;
using TaxVision.Auth.Domain.Users;
using TaxVision.Auth.Tests.Domain;

namespace TaxVision.Auth.Tests.Application;

/// <summary>Firma del aviso vigente por el propio operador (DV2-22): una por versión y sesión completa reemitida.</summary>
public sealed class SignOperatorAttestationTests
{
    private const string TypedName = "Ada Operator Lovelace";

    private readonly AccountSessionFixture _world = new(UserActorType.PlatformAdmin);
    private readonly InMemoryOperatorNoticeRepository _notices = new();
    private readonly InMemoryOperatorAttestationRepository _attestations = new();
    private readonly FakeMessageBus _bus = new();

    private OperatorNoticeVersion Publish(int version)
    {
        var notice = OperatorAttestationTests.Published(version);
        _notices.Notices.Add(notice);
        return notice;
    }

    private async Task<Result<SignOperatorAttestationResponse>> SignAsync(
        Guid versionId,
        PlatformOperatorStamp? stamp = null
    )
    {
        var (sessionId, _) = await _world.StartWorkspaceSessionAsync();
        var requirement = new OperatorAttestationRequirement(
            Options.Create(new PlatformAttestationOptions { Enabled = true }),
            _notices,
            _attestations
        );
        return await SignOperatorAttestationHandler.Handle(
            new SignOperatorAttestationCommand(
                _world.Admin.Id,
                sessionId,
                SessionSurface.Workspace,
                versionId,
                TypedName,
                true,
                stamp
            ),
            _world.Users,
            _world.Sessions,
            _world.Tenants,
            _world.Roles,
            _notices,
            _attestations,
            _world.Jwt,
            ApplicationAccessTestKit.Gate(attestation: requirement),
            _world.Request,
            _world.UnitOfWork,
            _bus,
            CancellationToken.None
        );
    }

    [Fact]
    public async Task Only_the_current_version_can_be_signed()
    {
        var old = Publish(1);
        var current = Publish(2);

        var stale = await SignAsync(old.Id);
        var signed = await SignAsync(current.Id);

        Assert.Equal(AttestationErrors.VersionNotCurrent, stale.Error);
        Assert.True(signed.IsSuccess, signed.IsFailure ? signed.Error.Message : null);
        Assert.Equal(2, signed.Value.NoticeVersion);
        Assert.Equal(current.Id, Assert.Single(_attestations.Attestations).NoticeVersionId);
    }

    [Fact]
    public async Task Signing_returns_a_full_session_token()
    {
        var current = Publish(1);

        var signed = await SignAsync(current.Id);

        Assert.False(string.IsNullOrEmpty(signed.Value.AccessToken));
        Assert.False(_world.Jwt.AttestationOnly[^1]);
        Assert.False(_world.Jwt.Issued[^1].MfaEnrollmentOnly);
        Assert.False(_world.Jwt.PasswordChangeOnly[^1]);
    }

    [Fact]
    public async Task Signing_twice_is_harmless()
    {
        var current = Publish(1);

        var first = await SignAsync(current.Id, AuthOperatorStamps.Operator);
        var second = await SignAsync(current.Id, AuthOperatorStamps.Operator);

        Assert.True(second.IsSuccess);
        Assert.Equal(first.Value.AttestationId, second.Value.AttestationId);
        Assert.Equal(first.Value.SignedAtUtc, second.Value.SignedAtUtc);
        Assert.Single(_attestations.Attestations);
        Assert.Single(_bus.Published.OfType<PlatformOperatorActionRecordedIntegrationEvent>());
    }

    [Fact]
    public async Task Records_operator_audit_without_text()
    {
        var current = Publish(1);

        var signed = await SignAsync(current.Id, AuthOperatorStamps.Operator);

        var audit = AuthOperatorStamps.SingleAudit(_bus.Published);
        Assert.Equal(OperatorAttestationAudit.Signed, audit.Action);
        Assert.Equal(signed.Value.AttestationId.ToString(), audit.ResourceId);
        var recorded = $"{audit.BeforeJson}{audit.AfterJson}{audit.Reason}";
        Assert.DoesNotContain(TypedName, recorded);
        Assert.DoesNotContain(current.Text[..40], recorded);
        Assert.Contains(current.ContentHash, recorded);
    }
}
