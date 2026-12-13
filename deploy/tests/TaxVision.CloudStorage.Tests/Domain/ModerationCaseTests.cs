using BuildingBlocks.Platform.OperatorAudit;
using TaxVision.CloudStorage.Domain.Moderation;

namespace TaxVision.CloudStorage.Tests.Domain;

/// <summary>F1-10 (PC-04, PC-09): caso de moderación con ticket y reporte manual a NCMEC.</summary>
public sealed class ModerationCaseTests
{
    private static readonly DateTime Now = new(2026, 12, 11, 10, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("bad ticket")]
    public void A_case_needs_a_ticket(string? ticket)
    {
        var opened = ModerationCase.Open(Guid.NewGuid(), Guid.NewGuid(), ticket, Guid.NewGuid(), Now);

        Assert.Equal(PlatformTicket.Required, opened.Error);
    }

    [Fact]
    public void A_new_case_is_open_with_its_ticket()
    {
        var opened = ModerationCase.Open(Guid.NewGuid(), Guid.NewGuid(), " SUP-9 ", Guid.NewGuid(), Now).Value;

        Assert.Equal("SUP-9", opened.TicketId);
        Assert.Equal(ModerationCaseState.Open, opened.State);
        Assert.True(opened.IsOpen);
    }

    [Fact]
    public void Starting_the_ncmec_report_keeps_the_case_open()
    {
        var item = Open();

        Assert.True(item.StartNcmecReport(Now).IsSuccess);
        Assert.True(item.StartNcmecReport(Now).IsSuccess);

        Assert.Equal(ModerationCaseState.NcmecReportStarted, item.State);
        Assert.Equal(Now, item.NcmecReportStartedAtUtc);
        Assert.True(item.IsOpen);
    }

    [Fact]
    public void The_cybertipline_number_needs_a_started_report()
    {
        var item = Open();

        Assert.Equal(ContentModerationErrors.NcmecReportNotStarted, item.RecordCyberTiplineReport("123456", Now).Error);
    }

    [Theory]
    [InlineData("")]
    [InlineData("12-34")]
    [InlineData("123456789012345678901")]
    public void The_cybertipline_number_must_be_digits(string number)
    {
        var item = Open();
        item.StartNcmecReport(Now);

        Assert.Equal(
            ContentModerationErrors.CyberTiplineReportNumberInvalid,
            item.RecordCyberTiplineReport(number, Now).Error
        );
    }

    [Fact]
    public void Recording_the_cybertipline_number_closes_the_case()
    {
        var item = Open();
        item.StartNcmecReport(Now);

        Assert.True(item.RecordCyberTiplineReport(" 123456 ", Now.AddHours(1)).IsSuccess);

        Assert.Equal(ModerationCaseState.NcmecReported, item.State);
        Assert.Equal("123456", item.CyberTiplineReportNumber);
        Assert.Equal(Now.AddHours(1), item.ClosedAtUtc);
        Assert.False(item.IsOpen);
    }

    private static ModerationCase Open() =>
        ModerationCase.Open(Guid.NewGuid(), Guid.NewGuid(), "SUP-1", Guid.NewGuid(), Now).Value;
}
