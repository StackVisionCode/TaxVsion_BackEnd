using TaxVision.Auth.Application.Platform.Queries;

namespace TaxVision.Auth.Tests.Application;

/// <summary>F1-10 (PC-03): la oficina ve lo que hizo TaxOffix en su cuenta, sin notas ni IP del operador (D-21).</summary>
public sealed class TaxOffixAccessQueryTests
{
    private static readonly Guid Office = Guid.Parse("0a6a2a7e-34d4-4bb5-a3b0-8f9a3c5d7e11");

    [Fact]
    public async Task Lists_only_successful_actions_on_the_own_office()
    {
        var reader = new PlatformAuditTestKit.RecordingReader(PlatformAuditTestKit.Entry());

        var result = await ListTaxOffixAccessHandler.Handle(
            new ListTaxOffixAccessQuery(Office, Page: 2, Size: 500),
            reader,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        Assert.Equal(Office, reader.Filter!.TargetTenantId);
        Assert.Equal("Succeeded", reader.Filter.Outcome);
        Assert.Null(reader.Filter.OperatorUserId);
        Assert.Contains("cloudstorage.moderation.ncmec_reported", reader.Filter.ExcludedActions!);
        Assert.Equal((2, ListTaxOffixAccessHandler.MaxPageSize), reader.Requested);
    }

    [Fact]
    public async Task Rows_carry_no_notes_ip_or_operator()
    {
        var entry = PlatformAuditTestKit.Entry(reason: "Internal note about the office");
        var reader = new PlatformAuditTestKit.RecordingReader(entry);

        var result = await ListTaxOffixAccessHandler.Handle(new ListTaxOffixAccessQuery(Office), reader, default);

        var row = Assert.Single(result.Value.Items);
        Assert.Equal(entry.Id, row.Id);
        Assert.Equal(entry.Action, row.Action);
        Assert.Equal(TaxOffixAccessEntryResponse.StaffActor, row.Actor);
        var names = typeof(TaxOffixAccessEntryResponse).GetProperties().Select(p => p.Name).ToList();
        Assert.DoesNotContain("Reason", names);
        Assert.DoesNotContain("IpMasked", names);
        Assert.DoesNotContain("OperatorUserId", names);
        Assert.DoesNotContain("BeforeJson", names);
        Assert.DoesNotContain("AfterJson", names);
    }

    [Fact]
    public async Task Automatic_actions_show_as_system()
    {
        var reader = new PlatformAuditTestKit.RecordingReader(PlatformAuditTestKit.SystemEntry());

        var result = await ListTaxOffixAccessHandler.Handle(new ListTaxOffixAccessQuery(Office), reader, default);

        Assert.Equal(TaxOffixAccessEntryResponse.SystemActor, Assert.Single(result.Value.Items).Actor);
    }
}
