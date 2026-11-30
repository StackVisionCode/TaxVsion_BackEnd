using TaxVision.Campaigns.Domain.Campaigns;

namespace TaxVision.Campaigns.Tests.Domain;

/// <summary>
/// Aviso In-App de la campaña: título 200, cuerpo 1 000, solo el nombre como variable, caducidad 1–90 días (30 por
/// defecto) y un botón opcional de una lista cerrada de destinos.
/// </summary>
public sealed class InAppNoticeTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid User = Guid.NewGuid();

    [Fact]
    public void A_notice_without_expiry_or_button_lasts_thirty_days()
    {
        var notice = InAppNotice.Create("Office news", "Hi {{first_name}}").Value;

        Assert.Equal(30, notice.ExpiresAfterDays);
        Assert.Null(notice.Action);
        Assert.Equal(
            new DateTime(2026, 12, 29, 0, 0, 0, DateTimeKind.Utc),
            notice.ExpiresAt(new DateTime(2026, 11, 29))
        );
    }

    [Fact]
    public void A_title_over_two_hundred_characters_is_rejected()
    {
        var result = InAppNotice.Create(new string('t', 201), "body");

        Assert.Equal("Campaign.Content.InAppTitleTooLong", result.Error.Code);
        Assert.Equal(200, result.Error.Params!["max"]);
    }

    [Fact]
    public void A_body_over_one_thousand_characters_is_rejected()
    {
        var result = InAppNotice.Create("Title", new string('b', 1001));

        Assert.Equal("Campaign.Content.InAppBodyTooLong", result.Error.Code);
        Assert.Equal(1000, result.Error.Params!["max"]);
    }

    [Fact]
    public void Email_and_phone_variables_are_not_allowed()
    {
        var result = InAppNotice.Create("Title", "Write to {{email}}");

        Assert.Equal("Campaign.Content.VariableNotAllowed", result.Error.Code);
        Assert.Equal("email", result.Error.Params!["variable"]);
        Assert.Equal(
            "Only {{first_name}} and {{full_name}} can be used in push and in-app messages.",
            result.Error.Message
        );
    }

    [Theory]
    [InlineData(0)]
    [InlineData(91)]
    public void An_expiry_outside_one_to_ninety_days_is_rejected(int days)
    {
        var result = InAppNotice.Create("Title", "body", days);

        Assert.Equal("Campaign.Content.InAppExpiryOutOfRange", result.Error.Code);
        Assert.Equal((1, 90), ((int)result.Error.Params!["min"]!, (int)result.Error.Params["max"]!));
    }

    [Fact]
    public void The_button_points_to_a_listed_destination()
    {
        var notice = InAppNotice.Create("Title", "body", 90, "documents").Value;

        Assert.Equal(90, notice.ExpiresAfterDays);
        Assert.Equal(CampaignInAppAction.Documents, notice.Action);
    }

    [Theory]
    [InlineData("https://example.com")]
    [InlineData("Dashboard")]
    [InlineData("0")]
    [InlineData("Payments")]
    [InlineData("Signatures")]
    [InlineData("Documents,Forms")]
    public void A_button_outside_the_list_is_rejected(string action)
    {
        var result = InAppNotice.Create("Title", "body", null, action);

        Assert.Equal("Campaign.Content.InAppActionNotAllowed", result.Error.Code);
    }

    [Fact]
    public void Own_in_app_content_keeps_the_expiry_and_the_button()
    {
        var campaign = Draft(CampaignChannel.InApp, "body");

        var set = campaign.SetChannelContent(CampaignChannel.InApp, null, "Title", "Hi", 7, "Forms");

        Assert.True(set.IsSuccess);
        var notice = campaign.InAppNoticeForDelivery().Value;
        Assert.Equal(
            ("Title", "Hi", 7, CampaignInAppAction.Forms),
            (notice.Title, notice.Body, notice.ExpiresAfterDays, notice.Action)
        );
    }

    [Fact]
    public void Own_in_app_content_with_a_long_title_reports_the_in_app_limit()
    {
        var campaign = Draft(CampaignChannel.InApp, "body");

        var set = campaign.SetChannelContent(CampaignChannel.InApp, null, new string('t', 201), "Hi");

        Assert.Equal("Campaign.Content.InAppTitleTooLong", set.Error.Code);
    }

    [Fact]
    public void Without_own_content_the_base_message_must_fit_in_app()
    {
        var campaign = Draft(CampaignChannel.InApp, new string('b', 1001));

        var ready = campaign.MarkReady();

        Assert.Equal("Campaign.Content.InAppBodyTooLong", ready.Error.Code);
    }

    [Fact]
    public void Without_own_content_the_base_subject_and_message_go_with_the_defaults()
    {
        var campaign = Draft(CampaignChannel.InApp, "Base body");

        var notice = campaign.InAppNoticeForDelivery().Value;

        Assert.Equal(("subj", "Base body", 30), (notice.Title, notice.Body, notice.ExpiresAfterDays));
        Assert.True(campaign.MarkReady().IsSuccess);
    }

    private static Campaign Draft(CampaignChannel channels, string message) =>
        Campaign.Create(Tenant, User, "Spring", channels, message, "subj", CampaignPurpose.OfficeUpdate).Value;
}
