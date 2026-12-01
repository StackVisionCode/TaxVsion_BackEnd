using TaxVision.Connectors.Domain.Accounts;

namespace TaxVision.Connectors.Tests.Accounts;

/// <summary>
/// SCR-PC: tope diario de correos automáticos por buzón. Vive en la política de plataforma de Connectors (base de
/// datos), con 500 por defecto en código; PlatformAdmin lo cambia con motivo y queda en el historial.
/// </summary>
public sealed class AutomatedDailyCapTests
{
    private static readonly DateTime Now = new(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc);
    private static readonly Guid Admin = Guid.NewGuid();

    [Fact]
    public void The_default_is_five_hundred()
    {
        Assert.Equal(500, MailboxQuotaPolicy.CreateDefault(Now).AutomatedDailyCap);
    }

    [Fact]
    public void A_change_needs_a_reason_and_leaves_history()
    {
        var policy = MailboxQuotaPolicy.CreateDefault(Now);

        Assert.Equal(
            "MailboxQuotaPolicy.ReasonRequired",
            policy.ChangeAutomatedDailyCap(300, " ", Admin, Now).Error.Code
        );
        Assert.True(policy.ChangeAutomatedDailyCap(300, "Gmail limits", Admin, Now).IsSuccess);

        Assert.Equal(300, policy.AutomatedDailyCap);
        var change = Assert.Single(policy.Changes);
        Assert.Equal("AutomatedDailyCap", change.Setting);
        Assert.Equal("500", change.Before);
        Assert.Equal("300", change.After);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(10001)]
    public void Out_of_range_is_rejected(int cap)
    {
        var policy = MailboxQuotaPolicy.CreateDefault(Now);

        var result = policy.ChangeAutomatedDailyCap(cap, "test", Admin, Now);

        Assert.Equal("MailboxQuotaPolicy.InvalidAutomatedDailyCap", result.Error.Code);
    }
}
