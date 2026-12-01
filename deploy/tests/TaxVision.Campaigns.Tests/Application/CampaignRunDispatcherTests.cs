using BuildingBlocks.Messaging.CampaignsIntegrationEvents;
using TaxVision.Campaigns.Application.Runs.Commands;
using TaxVision.Campaigns.Application.Unsubscribes;
using TaxVision.Campaigns.Domain.Campaigns;
using TaxVision.Campaigns.Domain.FreeChannels;
using TaxVision.Campaigns.Domain.Offices;
using TaxVision.Campaigns.Domain.Runs;
using TaxVision.Campaigns.Domain.Unsubscribes;
using TaxVision.Campaigns.Tests.Fakes;

namespace TaxVision.Campaigns.Tests.Application;

/// <summary>
/// Lo que viaja en cada dispatch: la frescura de dispositivos en Push (CMP-030), el aviso In-App con su caducidad y
/// botón, y el enlace del Push (al aviso In-App si van juntos; si no, a la portada del portal).
/// </summary>
public sealed class CampaignRunDispatcherTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid Actor = Guid.NewGuid();

    [Fact]
    public async Task Push_dispatches_carry_the_policy_freshness_window_and_email_does_not()
    {
        var policy = TestPolicies.Default();
        policy.ChangeDeviceFreshness(DeviceFreshness.FromDays(45).Value, "Longer season", Actor, DateTime.UtcNow);
        var campaign = Campaign
            .Create(
                Tenant,
                Actor,
                "News",
                CampaignChannel.Email | CampaignChannel.Push,
                "body",
                "subj",
                CampaignPurpose.OfficeUpdate
            )
            .Value;
        var run = CampaignRun
            .Start(
                Tenant,
                campaign.Id,
                Actor,
                "Manual",
                [
                    new RunRecipientDraft("c-1", CampaignChannel.Push, null, null),
                    new RunRecipientDraft("ana@x.com", CampaignChannel.Email, "ana@x.com", null),
                ]
            )
            .Value;
        var dispatcher = new CampaignRunDispatcher(
            new FakeCampaignRepository(),
            new FakeSenderProfileRepository(),
            new FakeFreeChannelLimitsReader(policy.Limits),
            TestFreeChannelQuota.Create()
        );

        var dispatches = await dispatcher.StartDispatchingAsync(run, campaign, "corr", CancellationToken.None);

        Assert.Equal(45, dispatches.Single(d => d.Channel == "Push").DeviceMaxIdleDays);
        Assert.Null(dispatches.Single(d => d.Channel == "Email").DeviceMaxIdleDays);
    }

    [Fact]
    public async Task In_app_dispatches_carry_the_notice_text_expiry_and_button()
    {
        var customer = Guid.NewGuid();
        var campaign = Draft(CampaignChannel.InApp);
        campaign.SetChannelContent(CampaignChannel.InApp, null, "Office closed", "Hi {{first_name}}", 7, "Documents");
        var run = Run(campaign, new RunRecipientDraft(customer.ToString("N"), CampaignChannel.InApp, null, null));
        var before = DateTime.UtcNow;

        var inApp = (await Dispatcher().StartDispatchingAsync(run, campaign, "corr", CancellationToken.None)).Single();

        Assert.Equal(("Office closed", "Hi {{first_name}}"), (inApp.Subject, inApp.Body));
        Assert.Equal(
            ("Customer", "OfficeUpdate", "Documents"),
            (inApp.RecipientKind, inApp.Purpose, inApp.InAppAction)
        );
        Assert.InRange(inApp.ExpiresAtUtc!.Value, before.AddDays(7), DateTime.UtcNow.AddDays(7));
        Assert.Null(inApp.ActionPath);
    }

    [Fact]
    public async Task With_in_app_in_the_same_run_the_push_opens_the_in_app_notice()
    {
        var customer = Guid.NewGuid();
        var campaign = Draft(CampaignChannel.Push | CampaignChannel.InApp);
        var run = Run(
            campaign,
            new RunRecipientDraft(customer.ToString("N"), CampaignChannel.Push, null, null),
            new RunRecipientDraft(customer.ToString("N"), CampaignChannel.InApp, null, null)
        );

        var dispatches = await Dispatcher().StartDispatchingAsync(run, campaign, "corr", CancellationToken.None);

        var push = dispatches.Single(d => d.Channel == "Push");
        Assert.Equal($"/n/open?ev={CampaignInAppNoticeId.For(run.Id, customer)}", push.ActionPath);
    }

    [Fact]
    public async Task A_push_alone_opens_the_portal_home()
    {
        var campaign = Draft(CampaignChannel.Push);
        var run = Run(campaign, new RunRecipientDraft(Guid.NewGuid().ToString("N"), CampaignChannel.Push, null, null));

        var push = (await Dispatcher().StartDispatchingAsync(run, campaign, "corr", CancellationToken.None)).Single();

        Assert.Equal("/client/dashboard", push.ActionPath);
    }

    [Fact]
    public async Task A_push_whose_in_app_was_skipped_opens_the_portal_home()
    {
        var customer = Guid.NewGuid().ToString("N");
        var campaign = Draft(CampaignChannel.Push | CampaignChannel.InApp);
        var run = Run(
            campaign,
            new RunRecipientDraft(customer, CampaignChannel.Push, null, null),
            new RunRecipientDraft(customer, CampaignChannel.InApp, null, null, SkipReason: "frequency_cap")
        );

        var dispatches = await Dispatcher().StartDispatchingAsync(run, campaign, "corr", CancellationToken.None);

        Assert.Equal("/client/dashboard", dispatches.Single().ActionPath);
    }

    [Fact]
    public async Task Email_dispatches_carry_a_stable_unsubscribe_token_and_the_office_footer()
    {
        var unsubscribes = new InMemoryUnsubscribes();
        var offices = new InMemoryOffices();
        var office = OfficeFooterRef.Create(Tenant);
        office.Apply(1, "Smith Tax", "1 Main St, Austin, TX 78701", DateTime.UtcNow);
        await offices.AddAsync(office, CancellationToken.None);
        var campaign = Draft(CampaignChannel.Email | CampaignChannel.Sms);
        var dispatcher = new CampaignRunDispatcher(
            new FakeCampaignRepository(),
            new FakeSenderProfileRepository(),
            new FakeFreeChannelLimitsReader(TestPolicies.Default().Limits),
            TestFreeChannelQuota.Create(),
            unsubscribes,
            offices
        );

        var first = await dispatcher.StartDispatchingAsync(
            Run(
                campaign,
                new RunRecipientDraft("c-1", CampaignChannel.Email, "Ana@X.com", null),
                new RunRecipientDraft("c-1", CampaignChannel.Sms, null, "+15550100")
            ),
            campaign,
            "corr",
            CancellationToken.None
        );
        var second = await dispatcher.StartDispatchingAsync(
            Run(campaign, new RunRecipientDraft("c-1", CampaignChannel.Email, "ana@x.com", null)),
            campaign,
            "corr",
            CancellationToken.None
        );

        var email = first.Single(d => d.Channel == "Email");
        Assert.Equal(unsubscribes.Rows.Single().Token, email.UnsubscribeToken);
        Assert.Equal(("Smith Tax", "1 Main St, Austin, TX 78701"), (email.OfficeName, email.OfficePostalAddress));
        // El token se reutiliza entre campañas; el SMS no lleva pie de correo.
        Assert.Equal(email.UnsubscribeToken, second.Single().UnsubscribeToken);
        Assert.Null(first.Single(d => d.Channel == "Sms").UnsubscribeToken);
    }

    private sealed class InMemoryUnsubscribes : IEmailUnsubscribeRepository
    {
        public List<EmailUnsubscribe> Rows { get; } = [];

        public Task<EmailUnsubscribe?> FindByTokenAsync(string token, CancellationToken ct) =>
            Task.FromResult(Rows.Find(r => r.Token == token));

        public Task<IReadOnlyList<EmailUnsubscribe>> ListByEmailsAsync(
            Guid tenantId,
            IReadOnlyCollection<string> emails,
            CancellationToken ct
        ) =>
            Task.FromResult<IReadOnlyList<EmailUnsubscribe>>([
                .. Rows.Where(r =>
                    r.TenantId == tenantId && emails.Contains(r.Email, StringComparer.OrdinalIgnoreCase)
                ),
            ]);

        public Task AddAsync(EmailUnsubscribe row, CancellationToken ct)
        {
            Rows.Add(row);
            return Task.CompletedTask;
        }
    }

    private sealed class InMemoryOffices : IOfficeFooterRefRepository
    {
        private readonly List<OfficeFooterRef> _rows = [];

        public Task<OfficeFooterRef?> GetAsync(Guid tenantId, CancellationToken ct) =>
            Task.FromResult(_rows.Find(r => r.TenantId == tenantId));

        public Task AddAsync(OfficeFooterRef row, CancellationToken ct)
        {
            _rows.Add(row);
            return Task.CompletedTask;
        }
    }

    private static Campaign Draft(CampaignChannel channels) =>
        Campaign.Create(Tenant, Actor, "News", channels, "body", "subj", CampaignPurpose.OfficeUpdate).Value;

    private static CampaignRun Run(Campaign campaign, params RunRecipientDraft[] units) =>
        CampaignRun.Start(Tenant, campaign.Id, Actor, "Manual", units).Value;

    private static CampaignRunDispatcher Dispatcher() =>
        new(
            new FakeCampaignRepository(),
            new FakeSenderProfileRepository(),
            new FakeFreeChannelLimitsReader(TestPolicies.Default().Limits),
            TestFreeChannelQuota.Create()
        );
}
