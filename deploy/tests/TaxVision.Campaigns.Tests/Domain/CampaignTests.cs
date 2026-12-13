using TaxVision.Campaigns.Domain.Campaigns;

namespace TaxVision.Campaigns.Tests.Domain;

/// <summary>Propósito obligatorio, límites del contenido Push y campaña lista para enviar.</summary>
public sealed class CampaignTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid User = Guid.NewGuid();

    private static Campaign NewCampaign(CampaignChannel channels = CampaignChannel.Push) =>
        Campaign.Create(Tenant, User, "Spring", channels, "body", null, CampaignPurpose.OfficeUpdate).Value;

    [Fact]
    public void Create_without_purpose_is_rejected()
    {
        var result = Campaign.Create(Tenant, User, "Spring", CampaignChannel.Email, "body", "subj", purpose: null);

        Assert.True(result.IsFailure);
        Assert.Equal("Campaign.Purpose.Required", result.Error.Code);
    }

    // F3-06 (CA-16): el HTML que sale por la cuenta compartida no lleva scripts, formularios ni enlaces javascript.
    [Theory]
    [InlineData("<p>Hi</p><script>alert(1)</script>")]
    [InlineData("<iframe src=\"https://evil.test\"></iframe>")]
    [InlineData("<form action=\"https://evil.test\"><input name=\"ssn\"></form>")]
    [InlineData("<img src=\"x.png\" onerror=\"steal()\">")]
    [InlineData("<a href=\" JavaScript:steal()\">Pay</a>")]
    [InlineData("<meta http-equiv=\"refresh\" content=\"0;url=https://evil.test\">")]
    [InlineData("<a href=\"&#106;avascript:steal()\">Pay</a>")]
    [InlineData("<a href=\"java&#x09;script:steal()\">Pay</a>")]
    [InlineData("<a href=\"java\tscript:steal()\">Pay</a>")]
    [InlineData("<a href=\"\u0001javascript:steal()\">Pay</a>")]
    [InlineData("<img alt=\">\" src=x onerror=steal()>")]
    [InlineData("<svg><a><animate attributeName=\"href\" values=\"javascript:steal()\"/><text>Pay</text></a></svg>")]
    public void Unsafe_html_is_rejected(string html)
    {
        var result = Campaign.Create(
            Tenant,
            User,
            "Spring",
            CampaignChannel.Email,
            html,
            "subj",
            CampaignPurpose.Promotion
        );

        Assert.True(result.IsFailure);
        Assert.Equal("Campaign.UnsafeHtml", result.Error.Code);
    }

    [Fact]
    public void Ordinary_email_html_is_accepted()
    {
        const string html =
            "<style>.btn{color:#fff}</style><table><tr><td style=\"padding:8px\">Hi {{FirstName}}, read about our "
            + "online form below.</td></tr></table><a class=\"btn\" href=\"https://office.test/book\">Book</a>"
            + "<img src=\"https://cdn.test/logo.png\" alt=\"logo\" data-onboarding=\"1\">"
            + "<a href=\"javascript-guide.html\">Guide</a>";

        var result = Campaign.Create(
            Tenant,
            User,
            "Spring",
            CampaignChannel.Email,
            html,
            "subj",
            CampaignPurpose.Promotion
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
    }

    [Fact]
    public void Create_keeps_the_chosen_purpose()
    {
        var campaign = Campaign
            .Create(Tenant, User, "Spring", CampaignChannel.Email, "body", "subj", CampaignPurpose.Promotion)
            .Value;

        Assert.Equal(CampaignPurpose.Promotion, campaign.Purpose);
        Assert.Equal(CampaignPurpose.Promotion, campaign.PurposeForDelivery);
    }

    [Fact]
    public void ChoosePurpose_without_value_keeps_the_existing_one()
    {
        var campaign = NewCampaign();

        var result = campaign.ChoosePurpose(null);

        Assert.True(result.IsSuccess);
        Assert.Equal(CampaignPurpose.OfficeUpdate, campaign.Purpose);
    }

    [Fact]
    public void ChoosePurpose_changes_it_while_in_draft()
    {
        var campaign = NewCampaign();

        Assert.True(campaign.ChoosePurpose(CampaignPurpose.Promotion).IsSuccess);
        Assert.Equal(CampaignPurpose.Promotion, campaign.Purpose);
    }

    [Fact]
    public void Push_title_longer_than_65_characters_is_rejected()
    {
        var campaign = NewCampaign();

        var result = campaign.SetChannelContent(CampaignChannel.Push, null, new string('a', 66), "Hi");

        Assert.Equal("Campaign.Content.PushTitleTooLong", result.Error.Code);
        Assert.Equal(65, Assert.IsType<int>(result.Error.Params!["max"]));
    }

    [Fact]
    public void Push_body_longer_than_240_characters_is_rejected()
    {
        var campaign = NewCampaign();

        var result = campaign.SetChannelContent(CampaignChannel.Push, null, "Title", new string('b', 241));

        Assert.Equal("Campaign.Content.PushBodyTooLong", result.Error.Code);
        Assert.Equal(240, Assert.IsType<int>(result.Error.Params!["max"]));
    }

    [Fact]
    public void Push_content_with_phone_variable_is_rejected()
    {
        var campaign = NewCampaign();

        var result = campaign.SetChannelContent(CampaignChannel.Push, null, "Hi", "Call {{phone}} today");

        Assert.Equal("Campaign.Content.VariableNotAllowed", result.Error.Code);
        Assert.Equal("phone", result.Error.Params!["variable"]);
    }

    [Fact]
    public void Push_content_accepts_name_variables_within_limits()
    {
        var campaign = NewCampaign();

        var result = campaign.SetChannelContent(
            CampaignChannel.Push,
            null,
            new string('t', 65),
            "Hi {{first_name}}, {{ full_name }} " + new string('b', 200)
        );

        Assert.True(result.IsSuccess);
    }

    [Fact]
    public void Email_content_keeps_its_own_limits()
    {
        var campaign = NewCampaign(CampaignChannel.Email);

        var result = campaign.SetChannelContent(CampaignChannel.Email, new string('s', 100), null, "{{phone}}");

        Assert.True(result.IsSuccess);
    }

    [Fact]
    public void A_draft_campaign_is_not_ready_to_send()
    {
        var campaign = NewCampaign();

        Assert.Equal(CampaignErrors.NotReady, campaign.EnsureReadyToSend().Error);
        campaign.MarkReady();
        Assert.True(campaign.EnsureReadyToSend().IsSuccess);
    }

    [Fact]
    public void An_archived_campaign_cannot_be_sent()
    {
        var campaign = NewCampaign();
        campaign.Archive();

        Assert.Equal(CampaignErrors.Archived, campaign.EnsureReadyToSend().Error);
    }

    [Fact]
    public void MarkReady_checks_the_base_message_when_push_has_no_own_content()
    {
        var campaign = Campaign
            .Create(Tenant, User, "Spring", CampaignChannel.Push, new string('b', 241), null, CampaignPurpose.Promotion)
            .Value;

        var result = campaign.MarkReady();

        Assert.Equal("Campaign.Content.PushBodyTooLong", result.Error.Code);
        Assert.Equal(CampaignStatus.Draft, campaign.Status);
    }

    [Fact]
    public void MarkReady_checks_the_base_subject_as_the_push_title()
    {
        var campaign = Campaign
            .Create(
                Tenant,
                User,
                "Spring",
                CampaignChannel.Email | CampaignChannel.Push,
                "Hi",
                new string('s', 66),
                CampaignPurpose.Promotion
            )
            .Value;

        Assert.Equal("Campaign.Content.PushTitleTooLong", campaign.MarkReady().Error.Code);
    }

    [Fact]
    public void MarkReady_rejects_a_contact_variable_in_the_base_message_used_by_push()
    {
        var campaign = Campaign
            .Create(Tenant, User, "Spring", CampaignChannel.Push, "Call {{phone}}", null, CampaignPurpose.Promotion)
            .Value;

        var result = campaign.MarkReady();

        Assert.Equal("Campaign.Content.VariableNotAllowed", result.Error.Code);
        Assert.Equal("phone", result.Error.Params!["variable"]);
    }

    [Fact]
    public void MarkReady_uses_the_own_push_content_instead_of_the_base_message()
    {
        var campaign = Campaign
            .Create(
                Tenant,
                User,
                "Spring",
                CampaignChannel.Email | CampaignChannel.Push,
                "<p>" + new string('b', 1000) + "</p>",
                new string('s', 100),
                CampaignPurpose.Promotion
            )
            .Value;
        campaign.SetChannelContent(CampaignChannel.Push, null, "Spring sale", "Hi {{first_name}}");

        Assert.True(campaign.MarkReady().IsSuccess);
    }

    [Fact]
    public void MarkReady_without_push_keeps_the_base_message_limits()
    {
        var campaign = Campaign
            .Create(
                Tenant,
                User,
                "Spring",
                CampaignChannel.Email,
                new string('b', 1000) + " {{phone}}",
                new string('s', 100),
                CampaignPurpose.Promotion
            )
            .Value;

        Assert.True(campaign.MarkReady().IsSuccess);
    }
}
