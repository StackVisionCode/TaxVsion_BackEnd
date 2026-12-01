using TaxVision.Subscription.Application.Catalog.Revisions;
using TaxVision.Subscription.Domain.Plans;
using TaxVision.Subscription.Domain.ValueObjects;
using TaxVision.Subscription.Tests.TestDoubles;
using static TaxVision.Subscription.Tests.TestDoubles.CommercialCatalogFixture;

namespace TaxVision.Subscription.Tests.Application;

/// <summary>
/// F8 (COM-F8-PUB, 2026-11-30): desplegar publica las ediciones nuevas de Pro y Starter con la matriz aprobada, sin mover
/// a nadie (cada oficina sigue en su edición contratada) y sin poner a la venta Pro ni Starter. Enterprise ya trae esos
/// valores y no cambia.
/// </summary>
public sealed class CommercialEditionsRevisionTests
{
    [Fact]
    public async Task Deploying_publishes_the_new_editions_without_moving_anyone_or_selling_pro_and_starter()
    {
        var (enterprise, pro, starter) = (Plan("enterprise", onSale: true), Plan("pro"), Plan("starter"));
        var published = new[] { enterprise, pro, starter }.ToDictionary(
            p => p.Code.Value,
            p => p.GetPublishedVersion()!.Id
        );
        var offices = new[] { ActiveOn(enterprise), ActiveOn(pro), ActiveOn(starter) };

        var result = await ApplyAsync(new CommercialEditionsRevision(), [enterprise, pro, starter], offices);

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        Assert.Equal(published["enterprise"], enterprise.GetPublishedVersion()!.Id);
        foreach (var plan in new[] { pro, starter })
        {
            Assert.NotEqual(published[plan.Code.Value], plan.GetPublishedVersion()!.Id);
            Assert.True(plan.PublishedEditionDefines(CommercialEditionsRevision.MatrixFor(plan.Code.Value)!));
            Assert.False(plan.HasDraftEdition);
        }
        // Cada oficina sigue en la edición que contrató.
        Assert.Equal(
            [published["enterprise"], published["pro"], published["starter"]],
            offices.Select(office => office.PlanVersionId)
        );
        Assert.True(enterprise.IsOnSale);
        Assert.False(pro.IsOnSale);
        Assert.False(starter.IsOnSale);
    }

    // La edición vigente de Enterprise ya trae, por la plataforma, todo lo de la matriz: no hace falta otra.
    [Fact]
    public async Task Enterprise_already_carrying_the_matrix_gets_no_new_edition()
    {
        var enterprise = Plan("enterprise", onSale: true);

        var result = await ApplyAsync(new CommercialEditionsRevision(), [enterprise]);

        Assert.Contains("enterprise: published edition already current", result.Value);
        Assert.False(enterprise.HasDraftEdition);
        Assert.Single(enterprise.Versions);
    }

    [Fact]
    public async Task Enterprise_new_edition_only_adds_access_external_drive_and_unlimited_quotas()
    {
        var enterprise = EnterpriseWithoutCrmApp();
        var before = enterprise.GetPublishedVersion()!;

        await ApplyAsync(new CommercialEditionsRevision(), [enterprise]);
        var draft = enterprise.GetPublishedVersion()!;
        Assert.NotSame(before, draft);

        foreach (
            var key in new[]
            {
                "access.client_portal",
                "access.client_mobile",
                "access.crm_mobile",
                "feature.external_drive",
            }
        )
            Assert.Equal("True", Value(draft, key));
        foreach (
            var key in new[]
            {
                "signature.requests_per_period",
                "communication.max_concurrent_meetings",
                "email.max_connected_mailboxes",
            }
        )
            Assert.Equal("unlimited", Value(draft, key));
        // Nada baja: lo demás se copia de la edición vigente.
        foreach (
            var key in new[]
            {
                "seats.max",
                "storage.max_bytes",
                "communication.max_meeting_minutes",
                "financial.documents_per_month",
                // Grabación y transcripción: valor de plataforma (3000/1800) desde 2026-12-01.
                "communication.recording_minutes_per_period",
                "communication.transcript_minutes_per_period",
            }
        )
            Assert.Equal(Value(before, key), Value(draft, key));
        Assert.Equal(
            before.Features.Select(f => f.FeatureKey.Value).Order(),
            draft.Features.Select(f => f.FeatureKey.Value).Order()
        );
    }

    [Fact]
    public async Task New_editions_copy_the_published_prices_instead_of_fixing_them()
    {
        var pro = Plan("pro", monthly: 71m, yearly: 701m);

        await ApplyAsync(new CommercialEditionsRevision(), [pro]);

        var terms = CommercialTerms.Of(pro.GetPublishedVersion()!);
        Assert.Equal(Money.Create(71m, "USD").Value, terms.Prices[BillingCycle.Monthly]);
        Assert.Equal(Money.Create(701m, "USD").Value, terms.Prices[BillingCycle.Yearly]);
    }

    [Fact]
    public async Task Pro_and_starter_new_editions_carry_the_approved_matrix()
    {
        var (pro, starter) = (Plan("pro"), Plan("starter"));
        var before = pro.GetPublishedVersion()!;

        await ApplyAsync(new CommercialEditionsRevision(), [pro, starter]);

        var (p, s) = (pro.GetPublishedVersion()!, starter.GetPublishedVersion()!);
        Assert.Equal(
            ("250", "50"),
            (Value(p, "signature.requests_per_period"), Value(s, "signature.requests_per_period"))
        );
        Assert.Equal(
            ("5", "2"),
            (Value(p, "email.max_connected_mailboxes"), Value(s, "email.max_connected_mailboxes"))
        );
        Assert.Equal(("False", "False"), (Value(p, "access.client_mobile"), Value(s, "access.client_mobile")));
        Assert.Equal(("False", "False"), (Value(p, "access.crm_mobile"), Value(s, "access.crm_mobile")));
        Assert.Equal(("True", "False"), (Value(p, "access.client_portal"), Value(s, "access.client_portal")));
        Assert.Equal(("False", "False"), (Value(p, "feature.external_drive"), Value(s, "feature.external_drive")));
        Assert.Equal(("Email,Sms", "Email"), (Value(p, "signature.channels"), Value(s, "signature.channels")));
        Assert.Equal(
            ("True", "False"),
            (Value(p, "communication.recording_enabled"), Value(s, "communication.recording_enabled"))
        );
        Assert.Equal(
            ("600", "0"),
            (
                Value(p, "communication.recording_minutes_per_period"),
                Value(s, "communication.recording_minutes_per_period")
            )
        );
        Assert.Equal(
            ("25000", "5000"),
            (Value(p, "campaigns.push_recipients_per_period"), Value(s, "campaigns.push_recipients_per_period"))
        );
        // Los términos comerciales no salen de la matriz.
        Assert.Equal(Value(before, "storage.max_bytes"), Value(p, "storage.max_bytes"));
    }

    [Fact]
    public async Task Running_it_twice_publishes_once_and_an_admin_draft_is_left_alone()
    {
        var (enterprise, pro, starter) = (Plan("enterprise", onSale: true), Plan("pro"), Plan("starter"));
        // El PlatformAdmin ya tenía un borrador propio de Pro, con otros valores.
        pro.OpenDraft(14, [], Guid.Empty, DateTime.UtcNow);
        var adminDraft = Draft(pro);

        var first = await ApplyAsync(new CommercialEditionsRevision(), [enterprise, pro, starter]);
        var versions = enterprise.Versions.Count + pro.Versions.Count + starter.Versions.Count;
        var again = await ApplyAsync(new CommercialEditionsRevision(), [enterprise, pro, starter]);

        Assert.True(first.IsSuccess && again.IsSuccess);
        Assert.Contains("pro: another draft pending", first.Value);
        Assert.Same(adminDraft, Draft(pro));
        Assert.Contains("starter: published edition already current", again.Value);
        Assert.Equal(versions, enterprise.Versions.Count + pro.Versions.Count + starter.Versions.Count);
    }

    // Una base donde una corrida anterior dejó el borrador con la matriz: se publica ese mismo, sin abrir otro.
    [Fact]
    public async Task A_matrix_draft_left_by_an_earlier_run_is_published()
    {
        var pro = Plan("pro");
        var earlier = pro.PrepareDraftEdition(
            CommercialEditionsRevision.MatrixFor("pro")!,
            Guid.Empty,
            DateTime.UtcNow
        ).Value;
        var audit = new InMemoryCatalogAuditLog();

        var result = await ApplyAsync(new CommercialEditionsRevision(), [pro], audit: audit);

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        Assert.Same(earlier, pro.GetPublishedVersion());
        Assert.Equal(2, pro.Versions.Count);
        Assert.False(pro.IsOnSale);
        Assert.Contains(audit.Entries, entry => entry.EntityId == pro.Id);
    }

    [Fact]
    public async Task Publishing_the_new_enterprise_edition_moves_nobody()
    {
        var enterprise = EnterpriseWithoutCrmApp();
        var office = ActiveOn(enterprise);
        var contracted = office.PlanVersionId;

        var result = await ApplyAsync(new CommercialEditionsRevision(), [enterprise], [office]);

        Assert.True(result.IsSuccess);
        Assert.NotEqual(contracted, enterprise.GetPublishedVersion()!.Id);
        Assert.Equal(contracted, office.PlanVersionId);
        Assert.Equal("True", Value(enterprise.GetPublishedVersion()!, "access.crm_mobile"));
    }

    [Fact]
    public async Task A_plan_outside_the_matrix_is_skipped()
    {
        var other = Plan("testlive");

        var result = await ApplyAsync(new CommercialEditionsRevision(), [other]);

        Assert.True(result.IsSuccess);
        Assert.Single(other.Versions);
    }

    // Una edición vigente de Enterprise que todavía fija la app del CRM en False (p. ej. editada por API).
    private static SubscriptionPlan EnterpriseWithoutCrmApp()
    {
        var enterprise = Plan("enterprise", onSale: true);
        enterprise.RevisePlatformEntitlements(
            [
                new EntitlementSeed(
                    "access.crm_mobile",
                    TaxVision.Subscription.Domain.Entitlements.EntitlementValueType.Bool,
                    "False"
                ),
            ],
            Guid.Empty,
            DateTime.UtcNow
        );
        return enterprise;
    }
}
