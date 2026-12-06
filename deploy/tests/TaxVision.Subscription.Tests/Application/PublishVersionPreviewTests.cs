using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Subscription.Application.Catalog.Audit;
using TaxVision.Subscription.Application.Catalog.Confirmation;
using TaxVision.Subscription.Application.Plans.Commands.PublishDraftVersion;
using TaxVision.Subscription.Domain.Entitlements;
using TaxVision.Subscription.Domain.Plans;
using TaxVision.Subscription.Domain.Subscriptions;
using TaxVision.Subscription.Domain.Usage;
using TaxVision.Subscription.Tests.TestDoubles;
using static TaxVision.Subscription.Tests.TestDoubles.CommercialCatalogFixture;

namespace TaxVision.Subscription.Tests.Application;

/// <summary>
/// V2-F6-L06: antes de publicar una edición, el operador ve las oficinas del plan, las claves que cambian y las
/// oficinas que quedarían por encima del nuevo cupo. Sin vista previa no se publica.
/// </summary>
public sealed class PublishVersionPreviewTests
{
    [Fact]
    public async Task Lists_offices_over_new_limit()
    {
        var world = Scenario();

        var preview = (
            await world.Previewer.PreviewAsync(world.Plan.Id, world.Draft.Id, DateTime.UtcNow, CancellationToken.None)
        ).Value;

        Assert.Equal(2, preview.AffectedOffices);
        var mailboxes = Assert.Single(preview.KeysChanging, k => k.Key == "email.max_connected_mailboxes");
        Assert.Equal("5", mailboxes.To);
        var over = Assert.Single(preview.OfficesOverNewLimit);
        Assert.Equal(
            (world.Busy.TenantId, "email.max_connected_mailboxes", 6L, 5L),
            (over.TenantId, over.Key, over.Used, over.Limit)
        );
        Assert.False(string.IsNullOrWhiteSpace(preview.PreviewToken));
        Assert.Equal(PlanVersionStatus.Draft, world.Draft.Status);
    }

    internal sealed record World(
        SubscriptionPlan Plan,
        SubscriptionPlanVersion Draft,
        TenantSubscription Busy,
        TenantSubscription Quiet,
        PublishVersionPreviewer Previewer
    );

    internal static World Scenario()
    {
        var plan = Plan("enterprise", monthly: 99m, yearly: 999m, onSale: true, modules: CommercialModules);
        plan.RevisePlatformEntitlements(CommercialEditionMatrix.Enterprise, Guid.Empty, DateTime.UtcNow);
        var busy = ActiveOn(plan);
        var quiet = ActiveOn(plan);
        var draft = plan.OpenDraft(14, [], Guid.Empty, DateTime.UtcNow).Value;
        draft.ReplacePlatformEntitlements([
            new EntitlementSeed("email.max_connected_mailboxes", EntitlementValueType.Int, "5"),
        ]);
        var usage = new FakeTenantUsageSummaryRepository(
            Usage("email.max_connected_mailboxes", 6, busy.TenantId),
            Usage("email.max_connected_mailboxes", 2, quiet.TenantId)
        );
        var previewer = new PublishVersionPreviewer(
            new InMemoryPlanRepo(plan),
            new FakeModuleRepo(Modules()),
            new InMemoryPlanSubscriptions(busy, quiet),
            usage
        );
        return new World(plan, draft, busy, quiet, previewer);
    }

    internal static TenantUsageSummary Usage(string key, long used, Guid tenantId)
    {
        var start = DateTime.UtcNow.AddDays(-3);
        return TenantUsageSummary
            .Create(
                tenantId,
                TenantUsageReading
                    .Create(key, start.ToString("yyyy-MM-dd"), start, start.AddMonths(1), used, 0, 1, DateTime.UtcNow)
                    .Value
            )
            .Value;
    }
}

/// <summary>V2-F6-L06: publicar una edición exige el token vigente de su vista previa.</summary>
public sealed class PublishVersionTests
{
    [Fact]
    public async Task Requires_preview_token()
    {
        var world = PublishVersionPreviewTests.Scenario();

        var missing = await PublishAsync(world, null);
        var forged = await PublishAsync(world, ExpiringPreviewToken.Issue(DateTime.UtcNow.AddMinutes(5), "other"));
        var expired = await PublishAsync(world, ExpiringPreviewToken.Issue(DateTime.UtcNow.AddMinutes(-1), "other"));

        Assert.Equal("Plan.PublishPreviewRequired", missing.Error.Code);
        Assert.Equal("Plan.PublishPreviewStale", forged.Error.Code);
        Assert.Equal("Plan.PublishPreviewExpired", expired.Error.Code);
        Assert.Equal(PlanVersionStatus.Draft, world.Draft.Status);

        var preview = (
            await world.Previewer.PreviewAsync(world.Plan.Id, world.Draft.Id, DateTime.UtcNow, CancellationToken.None)
        ).Value;
        var published = await PublishAsync(world, preview.PreviewToken);

        Assert.True(published.IsSuccess, published.IsFailure ? published.Error.Code : null);
        Assert.Equal(PlanVersionStatus.Published, world.Draft.Status);
    }

    private static Task<BuildingBlocks.Results.Result> PublishAsync(
        PublishVersionPreviewTests.World world,
        string? token
    ) =>
        PublishDraftVersionHandler.Handle(
            new PublishDraftVersionCommand(world.Plan.Id, world.Draft.Id, Guid.NewGuid(), PreviewToken: token),
            new InMemoryPlanRepo(world.Plan),
            world.Previewer,
            new FakeUnitOfWork(),
            new InMemoryCatalogAuditLog(),
            new FakeCorrelationContext(),
            new CapturingMessageBus(),
            NullLogger<SubscriptionPlan>.Instance,
            CancellationToken.None
        );
}
