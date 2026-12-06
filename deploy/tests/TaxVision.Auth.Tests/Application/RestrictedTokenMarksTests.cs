using BuildingBlocks.Tenancy;
using Microsoft.Extensions.Options;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Application.Platform.Attestations;
using TaxVision.Auth.Domain.Platform;
using TaxVision.Auth.Domain.RefreshTokens;
using TaxVision.Auth.Domain.Users;
using TaxVision.Auth.Tests.Domain;

namespace TaxVision.Auth.Tests.Application;

/// <summary>
/// Tercera marca del token restringido (DV2-22): un operador sin firma del aviso vigente solo recibe el token «solo
/// aviso». Orden: cambio de contraseña → enrolamiento de MFA → aviso; nunca más de una.
/// </summary>
public sealed class RestrictedTokenMarksTests
{
    private readonly InMemoryOperatorNoticeRepository _notices = new();
    private readonly InMemoryOperatorAttestationRepository _attestations = new();
    private readonly InMemoryMfaRepository _mfa = new();

    private OperatorAttestationRequirement Requirement(bool enabled = true) =>
        new(Options.Create(new PlatformAttestationOptions { Enabled = enabled }), _notices, _attestations);

    private static User Operator() =>
        User.Register(PlatformTenant.Id, "Olga", "Ops", "olga@example.test", "hash", UserActorType.PlatformAdmin).Value;

    private OperatorNoticeVersion PublishCurrent(int version = 1)
    {
        var notice = OperatorAttestationTests.Published(version);
        _notices.Notices.Add(notice);
        return notice;
    }

    private Task<(bool PasswordChangeOnly, bool MfaEnrollmentOnly, bool AttestationOnly)> MarksAsync(
        User user,
        OperatorAttestationRequirement requirement,
        SessionSurface surface = SessionSurface.Workspace
    ) => RestrictedTokenMarks.ResolveAsync(user, surface, _mfa, mfaEnforced: true, requirement, CancellationToken.None);

    [Theory]
    [InlineData(SessionSurface.Workspace)]
    [InlineData(SessionSurface.SupportMobile)]
    public async Task Operator_without_current_signature_gets_attestation_only(SessionSurface surface)
    {
        var user = Operator();
        _mfa.Enroll(user);
        var old = PublishCurrent(1);
        _attestations.Attestations.Add(
            OperatorAttestation.Sign(user.Id, old, old.Id, "Olga Ops", true, null, DateTime.UtcNow).Value
        );
        PublishCurrent(2);

        var marks = await MarksAsync(user, Requirement(), surface);

        Assert.Equal((false, false, true), marks);
    }

    [Fact]
    public async Task Operator_who_signed_the_current_version_gets_a_full_token()
    {
        var user = Operator();
        _mfa.Enroll(user);
        var current = PublishCurrent();
        _attestations.Attestations.Add(
            OperatorAttestation.Sign(user.Id, current, current.Id, "Olga Ops", true, null, DateTime.UtcNow).Value
        );

        Assert.Equal((false, false, false), await MarksAsync(user, Requirement()));
    }

    [Fact]
    public async Task No_published_notice_means_no_mark()
    {
        var user = Operator();
        _mfa.Enroll(user);
        _notices.Notices.Add(
            OperatorNoticeVersion.Draft(OperatorNoticeVersionTests.ValidText(), Guid.NewGuid(), DateTime.UtcNow).Value
        );

        Assert.Equal((false, false, false), await MarksAsync(user, Requirement()));
    }

    [Fact]
    public async Task Disabled_flag_means_no_mark()
    {
        var user = Operator();
        _mfa.Enroll(user);
        PublishCurrent();

        Assert.Equal((false, false, false), await MarksAsync(user, Requirement(enabled: false)));
        Assert.False(new PlatformAttestationOptions().Enabled);
    }

    [Theory]
    [InlineData(UserActorType.TenantAdmin)]
    [InlineData(UserActorType.TenantEmployee)]
    [InlineData(UserActorType.CustomerPortal)]
    public async Task Office_users_are_never_marked(UserActorType actor)
    {
        var user = User.Register(
            Guid.NewGuid(),
            "Eve",
            "Office",
            "eve@example.test",
            "hash",
            actor,
            actor == UserActorType.CustomerPortal ? Guid.NewGuid() : null
        ).Value;
        _mfa.Enroll(user);
        PublishCurrent();

        Assert.Equal((false, false, false), await MarksAsync(user, Requirement()));
    }

    [Fact]
    public async Task Password_change_and_mfa_enrollment_come_first()
    {
        var user = Operator();
        PublishCurrent();
        user.RequireChange();

        Assert.Equal((true, false, false), await MarksAsync(user, Requirement()));

        user.ChangePassword("new-hash", DateTime.UtcNow);
        Assert.Equal((false, true, false), await MarksAsync(user, Requirement()));

        _mfa.Enroll(user);
        Assert.Equal((false, false, true), await MarksAsync(user, Requirement()));
    }
}
