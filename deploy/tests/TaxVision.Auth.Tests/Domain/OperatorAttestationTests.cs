using TaxVision.Auth.Domain.Platform;

namespace TaxVision.Auth.Tests.Domain;

/// <summary>Firma del aviso §7216 por un operador (DV2-22).</summary>
public sealed class OperatorAttestationTests
{
    private static readonly Guid OperatorId = Guid.NewGuid();
    private static readonly DateTime Now = new(2026, 12, 3, 12, 0, 0, DateTimeKind.Utc);

    internal static OperatorNoticeVersion Published(int version = 1)
    {
        var notice = OperatorNoticeVersion.Draft(OperatorNoticeVersionTests.ValidText(), Guid.NewGuid(), Now).Value;
        notice.Publish(version, Guid.NewGuid(), "Publishing the confidentiality notice", Now);
        return notice;
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData(" A ", true)]
    [InlineData("Carlos Diaz", null)]
    public void Requires_typed_name_and_declared_location(string? typedName, bool? located)
    {
        var notice = Published();

        var signed = OperatorAttestation.Sign(OperatorId, notice, notice.Id, typedName, located, null, Now);

        Assert.True(signed.IsFailure);
        Assert.Equal(
            located is null ? AttestationErrors.LocationRequired : AttestationErrors.TypedNameInvalid,
            signed.Error
        );
    }

    [Fact]
    public void Signing_records_the_version_and_its_hash()
    {
        var notice = Published(3);

        var signed = OperatorAttestation.Sign(
            OperatorId,
            notice,
            notice.Id,
            " Carlos Diaz ",
            false,
            "203.0.113.0/24",
            Now
        );

        Assert.True(signed.IsSuccess);
        var attestation = signed.Value;
        Assert.Equal(OperatorId, attestation.UserId);
        Assert.Equal(notice.Id, attestation.NoticeVersionId);
        Assert.Equal(3, attestation.NoticeVersion);
        Assert.Equal(notice.ContentHash, attestation.ContentHash);
        Assert.Equal("Carlos Diaz", attestation.TypedFullName);
        Assert.False(attestation.LocatedInUnitedStates);
        Assert.Equal("203.0.113.0/24", attestation.IpMasked);
    }

    [Fact]
    public void A_draft_or_another_version_cannot_be_signed()
    {
        var draft = OperatorNoticeVersion.Draft(OperatorNoticeVersionTests.ValidText(), Guid.NewGuid(), Now).Value;
        var current = Published();

        Assert.Equal(
            AttestationErrors.VersionNotCurrent,
            OperatorAttestation.Sign(OperatorId, draft, draft.Id, "Carlos Diaz", true, null, Now).Error
        );
        Assert.Equal(
            AttestationErrors.VersionNotCurrent,
            OperatorAttestation.Sign(OperatorId, current, Guid.NewGuid(), "Carlos Diaz", true, null, Now).Error
        );
    }

    [Fact]
    public void Location_correction_requires_reason_and_another_person()
    {
        var notice = Published();
        var attestation = OperatorAttestation.Sign(OperatorId, notice, notice.Id, "Carlos Diaz", true, null, Now).Value;
        var reviewer = Guid.NewGuid();

        var self = attestation.CorrectLocation(false, "Moved abroad last month", OperatorId, Now);
        var noReason = attestation.CorrectLocation(false, "short", reviewer, Now);
        var noLocation = attestation.CorrectLocation(null, "Moved abroad last month", reviewer, Now);
        Assert.Equal(AttestationErrors.SelfCorrection, self.Error);
        Assert.True(noReason.IsFailure);
        Assert.Equal(AttestationErrors.LocationRequired, noLocation.Error);
        Assert.True(attestation.LocatedInUnitedStates);

        var corrected = attestation.CorrectLocation(false, "Moved abroad last month", reviewer, Now);

        Assert.True(corrected.IsSuccess);
        Assert.False(attestation.LocatedInUnitedStates);
        Assert.Equal(reviewer, attestation.LocationCorrectedByUserId);
        Assert.Equal("Moved abroad last month", attestation.LocationCorrectionReason);
        Assert.Equal(Now, attestation.LocationCorrectedAtUtc);
    }
}
