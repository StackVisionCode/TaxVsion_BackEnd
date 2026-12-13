using TaxVision.CloudStorage.Domain.Files;

namespace TaxVision.CloudStorage.Tests.Domain;

// F2-03 (CP-22): un archivo infectado sin legal hold sale de la cuarentena a los 30 días (por la papelera, que lo
// purga con todas sus versiones).
public sealed class InfectedFileRetirementTests
{
    private static readonly DateTime ScannedAt = new(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void An_infected_file_older_than_30_days_goes_to_the_bin_to_be_purged_now()
    {
        var file = InfectedFile();
        var now = ScannedAt.AddDays(31);

        Assert.True(file.RetireInfected(now).IsSuccess);
        Assert.Equal(FileStatus.SoftDeleted, file.Status);
        Assert.Equal(now, file.SoftDeleteExpiresAtUtc);
    }

    [Fact]
    public void A_recent_one_or_one_under_legal_hold_stays()
    {
        var recent = InfectedFile();
        var held = InfectedFile();
        held.PlaceLegalHold(LegalHoldOrigin.TaxOffix);

        Assert.True(recent.RetireInfected(ScannedAt.AddDays(29)).IsFailure);
        Assert.True(held.RetireInfected(ScannedAt.AddDays(90)).IsFailure);
        Assert.Equal(FileStatus.Infected, recent.Status);
        Assert.Equal(FileStatus.Infected, held.Status);
    }

    private static FileObject InfectedFile()
    {
        var tenantId = Guid.NewGuid();
        var key = ObjectKey.Create($"tenants/{tenantId:N}/tenant/documents/2026/{Guid.NewGuid():N}.pdf").Value;
        var file = FileObject
            .Register(
                Guid.NewGuid(),
                tenantId,
                OwnerType.Tenant,
                null,
                FolderType.Documents,
                2026,
                key,
                "doc.pdf",
                "application/pdf",
                10,
                Guid.NewGuid(),
                ScannedAt,
                ScannedAt.AddHours(1)
            )
            .Value;
        file.MarkPendingScan(ScannedAt);
        file.MarkScanning();
        file.MarkInfected("Eicar", "application/pdf", ScannedAt);
        return file;
    }
}
