using BuildingBlocks.Entitlements;
using TaxVision.Subscription.Application.Catalog.Revisions;
using TaxVision.Subscription.Application.Subscriptions.Queries;
using TaxVision.Subscription.Domain.AddOns;
using TaxVision.Subscription.Domain.Entitlements;
using TaxVision.Subscription.Domain.Plans;
using TaxVision.Subscription.Tests.TestDoubles;
using static TaxVision.Subscription.Tests.TestDoubles.CommercialCatalogFixture;

namespace TaxVision.Subscription.Tests.Application;

/// <summary>
/// Decisión del dueño (2026-12-01): Enterprise deja de tener grabación y transcripción ilimitadas (3000 y 1800 min al
/// mes, valor de plataforma). Pro y Starter no cambian. Sin ilimitado, los add-ons de minutos se ofrecen a Enterprise.
/// </summary>
public sealed class EnterpriseRecordingMinutesRevisionTests
{
    private const string Recording = "communication.recording_minutes_per_period";
    private const string Transcript = "communication.transcript_minutes_per_period";

    [Fact]
    public void Enterprise_gets_3000_recording_and_1800_transcript_minutes_from_the_platform_value()
    {
        var values = Values(Plan("enterprise", onSale: true).GetPublishedVersion()!);

        Assert.Equal(("3000", "1800"), (values[Recording], values[Transcript]));
    }

    [Fact]
    public void Pro_and_starter_keep_their_minutes()
    {
        string Of(IReadOnlyCollection<EntitlementSeed> seeds, string key) =>
            seeds.Single(seed => seed.Key == key).DefaultValue;

        Assert.Equal(
            ("600", "300", "0", "0"),
            (
                Of(CommercialEditionMatrix.Pro, Recording),
                Of(CommercialEditionMatrix.Pro, Transcript),
                Of(CommercialEditionMatrix.Starter, Recording),
                Of(CommercialEditionMatrix.Starter, Transcript)
            )
        );
    }

    [Fact]
    public async Task The_revision_publishes_the_new_enterprise_edition_and_gives_its_offices_notice()
    {
        var enterprise = UnlimitedEnterprise();
        var before = enterprise.GetPublishedVersion()!.Id;
        var office = ActiveOn(enterprise);
        var migrations = new InMemorySubscriberMigrationRepo();

        var result = await ApplyAsync(
            new EnterpriseRecordingMinutesRevision(),
            [enterprise],
            [office],
            migrations: migrations
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        var published = enterprise.GetPublishedVersion()!;
        Assert.Equal(("3000", "1800"), (Value(published, Recording), Value(published, Transcript)));
        // PW-03: de ilimitado a un tope es peor; la oficina pasa en su renovación, con 30 días de aviso.
        Assert.Equal(before, office.PlanVersionId);
        Assert.Equal(published.Id, Assert.Single(migrations.Migrations).ToVersionId);

        var again = await ApplyAsync(new EnterpriseRecordingMinutesRevision(), [enterprise], [office]);
        Assert.Contains("already current", again.Value);
        Assert.Equal(published.Id, enterprise.GetPublishedVersion()!.Id);
    }

    [Theory]
    [InlineData(CommercialAddOnCatalog.Recording)]
    [InlineData(CommercialAddOnCatalog.Transcript)]
    public async Task Enterprise_is_offered_the_minute_add_ons_once_it_is_not_unlimited(string code)
    {
        var enterprise = UnlimitedEnterprise();
        var before = await EligibilityAsync(enterprise, code);

        await ApplyAsync(new EnterpriseRecordingMinutesRevision(), [enterprise]);
        var after = await EligibilityAsync(enterprise, code);

        Assert.NotEqual(AddOnEligibility.Available, before);
        Assert.Equal(AddOnEligibility.Available, after);
    }

    // Como está hoy en producción: la edición publicada fija los dos cupos en ilimitado.
    private static SubscriptionPlan UnlimitedEnterprise()
    {
        var plan = Plan("enterprise", onSale: true, modules: CommercialModules);
        plan.RevisePlatformEntitlements(
            [
                new(Recording, EntitlementValueType.Int, EntitlementValue.UnlimitedLiteral),
                new(Transcript, EntitlementValueType.Int, EntitlementValue.UnlimitedLiteral),
            ],
            Guid.Empty,
            DateTime.UtcNow
        );
        return plan;
    }

    private static async Task<string> EligibilityAsync(SubscriptionPlan plan, string code)
    {
        var addOn = Published(code);
        var account = await GetAccountSubscriptionHandler.Handle(
            new GetAccountSubscriptionQuery(Guid.NewGuid()),
            new FakeSubscriptionRepo(ActiveOn(plan)),
            new FakePlanRepo(plan),
            new FakeModuleRepo(Modules()),
            new CapturingSeatRepo(),
            new FakeAddOnDefinitionRepository(addOn),
            new FakeTenantAddOnRepo(),
            new FakeSeatPurchaseIntentRepository(),
            new FakeAddOnPurchaseIntentRepository(),
            new FakeEntitlementOverrideRepo(),
            new InMemoryCapabilityAvailability(),
            CancellationToken.None
        );
        return account.Value.AddOns.Single(item => item.Code == addOn.Code.Value).Eligibility;
    }
}
