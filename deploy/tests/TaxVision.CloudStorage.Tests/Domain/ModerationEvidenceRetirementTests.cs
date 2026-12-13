using TaxVision.CloudStorage.Domain.Files;
using TaxVision.CloudStorage.Domain.Legal;

namespace TaxVision.CloudStorage.Tests.Domain;

// CP-18 (D-41): la evidencia de moderación y los expedientes DMCA se guardan 3 años; después el archivo pierde el
// legal hold y va a la papelera ya vencido para que la purga lo borre.
public sealed class ModerationEvidenceRetirementTests
{
    private static readonly DateTime DecidedAt = new(2023, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly TimeSpan Retention = TimeSpan.FromDays(1095);

    [Fact]
    public void Rejected_evidence_older_than_the_period_loses_the_hold_and_goes_to_be_purged()
    {
        var file = Rejected();
        var now = DecidedAt.Add(Retention).AddDays(1);

        Assert.True(file.RetireModerationEvidence(now, Retention).IsSuccess);
        Assert.False(file.IsLegalHeld);
        Assert.Null(file.LegalHoldOrigin);
        Assert.Equal(FileStatus.SoftDeleted, file.Status);
        Assert.Equal(now, file.SoftDeleteExpiresAtUtc);
    }

    [Fact]
    public void Recent_evidence_or_a_hold_of_the_office_stays()
    {
        var recent = Rejected();
        var firm = Rejected(LegalHoldOrigin.Firm);
        var now = DecidedAt.Add(Retention).AddDays(1);

        Assert.True(recent.RetireModerationEvidence(DecidedAt.AddDays(30), Retention).IsFailure);
        Assert.True(firm.RetireModerationEvidence(now, Retention).IsFailure);
        Assert.True(recent.IsLegalHeld);
        Assert.Equal(LegalHoldOrigin.Firm, firm.LegalHoldOrigin);
    }

    // PC-09: la oficina (o un DMCA) también lo retenía; al vencer TaxOffix se queda con ese hold y no se borra.
    [Theory]
    [InlineData(LegalHoldOrigin.Firm)]
    [InlineData(LegalHoldOrigin.Dmca)]
    public void Evidence_also_held_by_someone_else_keeps_that_hold_when_the_period_ends(LegalHoldOrigin origin)
    {
        var file = Rejected(origin);
        Assert.True(file.HoldAsEvidence());
        var now = DecidedAt.Add(Retention).AddDays(1);

        Assert.True(file.RetireModerationEvidence(now, Retention).IsSuccess);

        Assert.True(file.IsLegalHeld);
        Assert.Equal(origin, file.LegalHoldOrigin);
        Assert.Equal(FileStatus.BlockedByPolicy, file.Status);
    }

    [Fact]
    public void The_office_lifts_or_places_its_own_hold_without_touching_the_one_of_taxoffix()
    {
        var file = Rejected(LegalHoldOrigin.Firm);
        file.HoldAsEvidence();

        Assert.True(file.LiftLegalHold(LegalHoldOrigin.Firm).IsSuccess);
        Assert.Equal(LegalHoldOrigin.TaxOffix, file.LegalHoldOrigin);
        Assert.Equal(FileErrors.LegalHoldNotYours, file.LiftLegalHold(LegalHoldOrigin.Firm).Error);

        Assert.True(file.PlaceLegalHold(LegalHoldOrigin.Firm).IsSuccess);
        Assert.True(file.RetireModerationEvidence(DecidedAt.Add(Retention).AddDays(1), Retention).IsSuccess);
        Assert.Equal(LegalHoldOrigin.Firm, file.LegalHoldOrigin);
    }

    [Fact]
    public void An_expired_dmca_notice_stops_holding_a_file_that_taxoffix_also_holds()
    {
        var file = TakenDown();
        file.HoldAsEvidence();

        Assert.True(file.RetireDmcaEvidence(DecidedAt.AddDays(1)).IsSuccess);

        Assert.True(file.IsLegalHeld);
        Assert.Equal(LegalHoldOrigin.TaxOffix, file.LegalHoldOrigin);
        Assert.Null(file.UnderlyingHoldOrigin);
    }

    [Fact]
    public void An_open_case_never_expires()
    {
        var item = TaxVision
            .CloudStorage.Domain.Moderation.ModerationCase.Open(
                Guid.NewGuid(),
                Guid.NewGuid(),
                "SUP-1",
                Guid.NewGuid(),
                DecidedAt
            )
            .Value;
        var later = DecidedAt.Add(Retention * 2);

        Assert.False(item.IsExpired(later, Retention));
        Assert.True(item.CloseWithoutReport(DecidedAt).IsSuccess);
        Assert.True(item.IsExpired(later, Retention));
    }

    [Fact]
    public void A_dmca_takedown_file_leaves_once_its_notice_expires()
    {
        var file = TakenDown();
        var notice = Notice(file);
        var now = DecidedAt.Add(Retention).AddDays(1);

        Assert.False(notice.IsExpired(DecidedAt.AddDays(30), Retention));
        Assert.True(notice.IsExpired(now, Retention));
        Assert.True(file.RetireDmcaEvidence(now).IsSuccess);
        Assert.False(file.IsLegalHeld);
        Assert.Equal(FileStatus.SoftDeleted, file.Status);
        Assert.True(Rejected().RetireDmcaEvidence(now).IsFailure);
    }

    [Fact]
    public void Evidence_already_in_the_recycle_bin_expires_there()
    {
        var file = Rejected();
        var now = DecidedAt.Add(Retention).AddDays(1);
        file.LiftLegalHold(LegalHoldOrigin.TaxOffix);
        file.SoftDelete(DecidedAt, TimeSpan.FromDays(9999));
        file.PlaceLegalHold(LegalHoldOrigin.TaxOffix);

        Assert.True(file.RetireModerationEvidence(now, Retention).IsSuccess);
        Assert.False(file.IsLegalHeld);
        Assert.Equal(now, file.SoftDeleteExpiresAtUtc);
    }

    internal static FileObject Rejected(
        LegalHoldOrigin origin = LegalHoldOrigin.TaxOffix,
        DateTime? at = null,
        Guid? tenantId = null
    )
    {
        var when = at ?? DecidedAt;
        var file = Registered(when, tenantId ?? Guid.NewGuid());
        file.MarkPendingReview("review", "application/pdf", ChecksumSha256.Create(new string('a', 64)).Value, when);
        file.RejectReview("Blocked after content review.", when);
        file.PlaceLegalHold(origin);
        return file;
    }

    internal static FileObject TakenDown(DateTime? at = null, Guid? tenantId = null)
    {
        var when = at ?? DecidedAt;
        var file = Registered(when, tenantId ?? Guid.NewGuid());
        file.MarkAvailable(ChecksumSha256.Create(new string('a', 64)).Value, "application/pdf", when);
        file.BlockForTakedown(when);
        file.PlaceLegalHold(LegalHoldOrigin.Dmca);
        return file;
    }

    internal static DmcaNotice Notice(FileObject file, DateTime? at = null) =>
        DmcaNotice
            .Register(
                Guid.NewGuid(),
                file.TenantId,
                file.Id,
                "Acme Rights Holder",
                ClaimantEmail.Create("legal@acme.example").Value,
                "desc",
                "desc",
                true,
                Guid.NewGuid(),
                at ?? DecidedAt
            )
            .Value;

    private static FileObject Registered(DateTime when, Guid tenantId)
    {
        var key = ObjectKey.Create($"tenants/{tenantId:N}/tenant/documents/2023/{Guid.NewGuid():N}.pdf").Value;
        var file = FileObject
            .Register(
                Guid.NewGuid(),
                tenantId,
                OwnerType.Tenant,
                null,
                FolderType.Documents,
                2023,
                key,
                "doc.pdf",
                "application/pdf",
                10,
                Guid.NewGuid(),
                when,
                when.AddHours(1)
            )
            .Value;
        file.MarkPendingScan(when);
        file.MarkScanning();
        return file;
    }
}
