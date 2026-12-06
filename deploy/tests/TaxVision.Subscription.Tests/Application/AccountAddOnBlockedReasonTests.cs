using TaxVision.Subscription.Application.Subscriptions.Queries;
using TaxVision.Subscription.Domain.AddOns;
using TaxVision.Subscription.Domain.Plans;
using TaxVision.Subscription.Domain.Subscriptions;
using TaxVision.Subscription.Domain.ValueObjects;
using TaxVision.Subscription.Tests.TestDoubles;
using static TaxVision.Subscription.Tests.TestDoubles.CommercialCatalogFixture;

namespace TaxVision.Subscription.Tests.Application;

/// <summary>
/// Un add-on bloqueado dice por qué: otro del mismo grupo, falta el módulo o la función que usa (con la clave), o la
/// suscripción no permite compras. Fuera de Blocked, el motivo va en null.
/// </summary>
public sealed class AccountAddOnBlockedReasonTests
{
    private static readonly Guid TenantId = Guid.NewGuid();

    [Fact]
    public async Task Another_addon_of_the_same_group_blocks_with_mutex_group()
    {
        var clientApp = Published(CommercialAddOnCatalog.ClientMobile);
        var crmApp = Published(CommercialAddOnCatalog.CrmMobile);

        var view = await ViewAsync(Starter(), CommercialAddOnCatalog.CrmMobile, [Active(clientApp)], clientApp, crmApp);

        Assert.Equal(
            (AddOnEligibility.Blocked, AddOnBlockedReason.MutexGroup, (string?)null),
            (view.Eligibility, view.BlockedReason, view.MissingKey)
        );
    }

    [Fact]
    public async Task A_missing_module_blocks_with_the_key_it_needs()
    {
        var aiDocuments = Published(CommercialAddOnCatalog.AiDocuments);

        var view = await ViewAsync(Starter(), CommercialAddOnCatalog.AiDocuments, [], aiDocuments);

        Assert.Equal(
            (AddOnEligibility.Blocked, AddOnBlockedReason.MissingPrerequisite, "module.financial_insights"),
            (view.Eligibility, view.BlockedReason, view.MissingKey)
        );
    }

    [Fact]
    public async Task A_subscription_that_cannot_buy_blocks_with_subscription_status()
    {
        var externalDrive = Published(CommercialAddOnCatalog.ExternalDrive);
        var starter = Starter();
        var subscription = ActiveOn(starter);
        Assert.True(subscription.SuspendForPolicyViolation("Unpaid", Guid.Empty, DateTime.UtcNow).IsSuccess);

        var view = await ViewAsync(subscription, starter, CommercialAddOnCatalog.ExternalDrive, [], [externalDrive]);

        Assert.Equal(
            (AddOnEligibility.Blocked, AddOnBlockedReason.SubscriptionStatus, (string?)null),
            (view.Eligibility, view.BlockedReason, view.MissingKey)
        );
    }

    [Fact]
    public async Task Outside_blocked_there_is_no_reason()
    {
        var externalDrive = Published(CommercialAddOnCatalog.ExternalDrive);

        var view = await ViewAsync(Starter(), CommercialAddOnCatalog.ExternalDrive, [], externalDrive);

        Assert.Equal(
            (AddOnEligibility.Available, (string?)null, (string?)null),
            (view.Eligibility, view.BlockedReason, view.MissingKey)
        );
    }

    private static SubscriptionPlan Starter()
    {
        var plan = Plan("starter", onSale: true);
        plan.RevisePlatformEntitlements(CommercialEditionMatrix.Starter, Guid.Empty, DateTime.UtcNow);
        return plan;
    }

    private static TenantAddOn Active(AddOnDefinition definition) =>
        TenantAddOn
            .Purchase(
                TenantId,
                definition,
                1,
                Money.Create(15m, "USD").Value,
                BillingCycle.Monthly,
                true,
                Guid.Empty,
                DateTime.UtcNow
            )
            .Value;

    private static Task<AccountAddOnView> ViewAsync(
        SubscriptionPlan plan,
        string code,
        TenantAddOn[] owned,
        params AddOnDefinition[] definitions
    ) => ViewAsync(ActiveOn(plan), plan, code, owned, definitions);

    private static async Task<AccountAddOnView> ViewAsync(
        TenantSubscription subscription,
        SubscriptionPlan plan,
        string code,
        TenantAddOn[] owned,
        AddOnDefinition[] definitions
    )
    {
        var result = await GetAccountSubscriptionHandler.Handle(
            new GetAccountSubscriptionQuery(TenantId),
            new FakeSubscriptionRepo(subscription),
            new FakePlanRepo(plan),
            new FakeModuleRepo(Modules()),
            new CapturingSeatRepo(),
            new FakeAddOnDefinitionRepository(definitions),
            new FakeTenantAddOnRepo(owned),
            new FakeSeatPurchaseIntentRepository(),
            new FakeAddOnPurchaseIntentRepository(),
            new FakeEntitlementOverrideRepo(),
            new InMemoryCapabilityAvailability(),
            CancellationToken.None
        );
        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        return result.Value.AddOns.Single(addOn => addOn.Code == code);
    }
}
