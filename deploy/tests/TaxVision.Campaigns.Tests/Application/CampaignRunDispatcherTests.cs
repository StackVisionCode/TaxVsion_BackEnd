using BuildingBlocks.Messaging.CampaignsIntegrationEvents;
using TaxVision.Campaigns.Application.Runs.Abstractions;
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
        var row = unsubscribes.Rows.Single();
        Assert.Equal(EmailUnsubscribe.HashToken(email.UnsubscribeToken!), row.Tokens[0].TokenHash);
        Assert.Equal(("Smith Tax", "1 Main St, Austin, TX 78701"), (email.OfficeName, email.OfficePostalAddress));
        // CA-23: una sola fila por destinatario; cada campaña lleva su token y el anterior sigue sirviendo. El SMS no
        // lleva pie de correo.
        Assert.NotEqual(email.UnsubscribeToken, second.Single().UnsubscribeToken);
        Assert.Equal(
            [
                EmailUnsubscribe.HashToken(email.UnsubscribeToken!),
                EmailUnsubscribe.HashToken(second.Single().UnsubscribeToken!),
            ],
            row.Tokens.Select(t => t.TokenHash)
        );
        Assert.Null(first.Single(d => d.Channel == "Sms").UnsubscribeToken);
    }

    // F1-04 (CA-07): el SMS de campaña lleva el nombre de la oficina para identificarla (sin dirección postal).
    [Fact]
    public async Task Sms_dispatches_carry_the_office_name()
    {
        var offices = new InMemoryOffices();
        var office = OfficeFooterRef.Create(Tenant);
        office.Apply(1, "Smith Tax", "1 Main St, Austin, TX 78701", DateTime.UtcNow);
        await offices.AddAsync(office, CancellationToken.None);
        var campaign = Draft(CampaignChannel.Sms);
        var dispatcher = new CampaignRunDispatcher(
            new FakeCampaignRepository(),
            new FakeSenderProfileRepository(),
            new FakeFreeChannelLimitsReader(TestPolicies.Default().Limits),
            TestFreeChannelQuota.Create(),
            new InMemoryUnsubscribes(),
            offices
        );

        var sms = (
            await dispatcher.StartDispatchingAsync(
                Run(campaign, new RunRecipientDraft("c-1", CampaignChannel.Sms, null, "+15550100")),
                campaign,
                "corr",
                CancellationToken.None
            )
        ).Single();

        Assert.Equal("Smith Tax", sms.OfficeName);
        Assert.Null(sms.OfficePostalAddress);
    }

    // Una oficina sin perfil guardado también se identifica: con el nombre con el que se registró.
    [Fact]
    public async Task Sms_of_an_office_without_a_saved_profile_carries_its_registered_name()
    {
        var campaign = Draft(CampaignChannel.Sms);
        var dispatcher = new CampaignRunDispatcher(
            new FakeCampaignRepository(),
            new FakeSenderProfileRepository(),
            new FakeFreeChannelLimitsReader(TestPolicies.Default().Limits),
            TestFreeChannelQuota.Create(),
            new InMemoryUnsubscribes(),
            new InMemoryOffices(),
            registeredNames: new RegisteredName("Lopez Tax LLC")
        );

        var sms = (
            await dispatcher.StartDispatchingAsync(
                Run(campaign, new RunRecipientDraft("c-1", CampaignChannel.Sms, null, "+15550100")),
                campaign,
                "corr",
                CancellationToken.None
            )
        ).Single();

        Assert.Equal("Lopez Tax LLC", sms.OfficeName);
    }

    private sealed class RegisteredName(string name) : IRegisteredOfficeNameClient
    {
        public Task<string?> GetAsync(Guid tenantId, CancellationToken ct) => Task.FromResult<string?>(name);
    }

    // F1-04 (CA-03): la franja TCPA es la del destinatario, no la de la oficina.
    [Fact]
    public async Task Sms_to_a_recipient_in_another_zone_waits_for_eight_in_their_own_morning()
    {
        // 10:00 en Nueva York (15:00Z) son las 7:00 en Los Ángeles (213) → abre a las 8:00 PT (16:00Z).
        var now = new DateTime(2026, 12, 10, 15, 0, 0, DateTimeKind.Utc);
        var campaign = Draft(CampaignChannel.Sms);
        var run = Run(
            campaign,
            new RunRecipientDraft("c-la", CampaignChannel.Sms, null, "+12135550100"),
            new RunRecipientDraft("c-ny", CampaignChannel.Sms, null, "+12125550100")
        );
        var dispatcher = ConsentDispatcher();
        var dispatches = await dispatcher.StartDispatchingAsync(run, campaign, "corr", CancellationToken.None);

        var deferred = await dispatcher.SmsDeferralsAsync(run, dispatches, now, CancellationToken.None);

        var la = dispatches.Single(d => d.PhoneE164 == "+12135550100");
        Assert.Equal(new DateTime(2026, 12, 10, 16, 0, 0, DateTimeKind.Utc), Assert.Single(deferred).Value);
        Assert.Equal(la.DispatchId, deferred.Single().Key);
    }

    // CA-03: sin dirección ni código de área de EE. UU., la franja de respaldo (14:00–21:00 del Este).
    [Fact]
    public async Task Sms_to_a_recipient_with_unknown_zone_uses_the_fallback_hours()
    {
        // 12:00 del Este (17:00Z): dentro de 8–21 en todas partes, pero antes de la franja de respaldo.
        var now = new DateTime(2026, 12, 10, 17, 0, 0, DateTimeKind.Utc);
        var campaign = Draft(CampaignChannel.Sms);
        var run = Run(campaign, new RunRecipientDraft("c-uk", CampaignChannel.Sms, null, "+447700900123"));
        var dispatcher = ConsentDispatcher();
        var dispatches = await dispatcher.StartDispatchingAsync(run, campaign, "corr", CancellationToken.None);

        var deferred = await dispatcher.SmsDeferralsAsync(run, dispatches, now, CancellationToken.None);

        Assert.Equal(new DateTime(2026, 12, 10, 19, 0, 0, DateTimeKind.Utc), Assert.Single(deferred).Value);
    }

    // CA-08 (D-16): sin remitente elegido, el correo responde a la oficina (Reply-To) por el SenderRef.
    [Fact]
    public async Task Email_dispatches_reply_to_the_office_when_no_sender_is_chosen()
    {
        var offices = new FakeOfficeFooterRefRepository().With(Tenant, "1 Main St, Austin, TX 78701");
        var campaign = Draft(CampaignChannel.Email);
        var dispatcher = new CampaignRunDispatcher(
            new FakeCampaignRepository(),
            new FakeSenderProfileRepository(),
            new FakeFreeChannelLimitsReader(TestPolicies.Default().Limits),
            TestFreeChannelQuota.Create(),
            new InMemoryUnsubscribes(),
            offices
        );

        var email = (
            await dispatcher.StartDispatchingAsync(
                Run(campaign, new RunRecipientDraft("c-1", CampaignChannel.Email, "ana@x.com", null)),
                campaign,
                "corr",
                CancellationToken.None
            )
        ).Single();

        Assert.Equal("office@smith.tax", email.SenderRef);
    }

    private static CampaignRunDispatcher ConsentDispatcher() =>
        new(
            new FakeCampaignRepository(),
            new FakeSenderProfileRepository(),
            new FakeFreeChannelLimitsReader(TestPolicies.Default().Limits),
            TestFreeChannelQuota.Create(),
            consentPolicy: new FakeMarketingConsentPolicyRepository(),
            smsWindows: new FakeCampaignSmsWindowRepository()
        );

    private sealed class InMemoryUnsubscribes : IEmailUnsubscribeRepository
    {
        public List<EmailUnsubscribe> Rows { get; } = [];

        public Task<EmailUnsubscribe?> FindByTokenAsync(string token, CancellationToken ct) =>
            Task.FromResult(Rows.Find(r => r.Tokens.Any(t => t.TokenHash == EmailUnsubscribe.HashToken(token))));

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
