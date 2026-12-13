using TaxVision.CloudStorage.Application.Administration;

namespace TaxVision.CloudStorage.Tests.Application;

/// <summary>PC-08: la oficina ve que hubo una acción legal o de moderación, no las notas, la IP ni el reclamante.</summary>
public sealed class StorageAuditRedactionTests
{
    private static AuditEntryResponse Entry(string action) =>
        new(
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            action,
            "success",
            "198.51.100.9",
            "corr",
            "Claimant: Jane Roe; reviewer notes",
            DateTime.UtcNow
        );

    [Theory]
    [InlineData("dmca.takedown.registered")]
    [InlineData("dmca.file.reinstated")]
    [InlineData("moderation.review")]
    [InlineData("file.legal_hold_set")]
    public void Platform_actions_reach_the_office_without_ip_or_notes(string action)
    {
        var shown = StorageAuditRedaction.ForOffice(Entry(action));

        Assert.Null(shown.IpAddress);
        Assert.Null(shown.Details);
        Assert.Equal(action, shown.Action);
    }

    [Theory]
    [InlineData("file.download")]
    [InlineData("dmca.counter_notice.submitted")]
    public void The_office_own_actions_stay_as_they_are(string action)
    {
        var entry = Entry(action);

        Assert.Equal(entry, StorageAuditRedaction.ForOffice(entry));
    }
}
