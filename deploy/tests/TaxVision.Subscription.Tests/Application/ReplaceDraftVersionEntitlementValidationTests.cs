using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Subscription.Application.Plans.Commands.ReplaceDraftVersion;
using TaxVision.Subscription.Domain.Plans;
using TaxVision.Subscription.Tests.TestDoubles;
using Xunit;

namespace TaxVision.Subscription.Tests.Application;

/// <summary>Un borrador de edición no guarda un valor fuera del rango técnico de su clave.</summary>
public sealed class ReplaceDraftVersionEntitlementValidationTests
{
    [Fact]
    public async Task Value_over_the_technical_maximum_is_not_saved()
    {
        var draft = new Draft();

        var result = await draft.ReplaceAsync(
            new DraftEntitlementInput("communication.max_meeting_minutes", "Int", "600", "Meeting length")
        );

        Assert.Equal("PlanEntitlement.ExceedsTechnicalMaximum", result.Error.Code);
        Assert.Equal("communication.max_meeting_minutes", result.Error.Params!["key"]);
        Assert.Equal(480L, result.Error.Params["max"]);
        Assert.Equal(0, draft.UnitOfWork.SaveChangesCallCount);
        Assert.Equal(draft.EntitlementsBefore, draft.CurrentEntitlements());
    }

    [Fact]
    public async Task Value_under_the_technical_minimum_is_not_saved()
    {
        var draft = new Draft();

        var result = await draft.ReplaceAsync(
            new DraftEntitlementInput("signature.max_pages_per_document", "Int", "0", "Pages")
        );

        Assert.Equal("PlanEntitlement.BelowTechnicalMinimum", result.Error.Code);
        Assert.Equal(0, draft.UnitOfWork.SaveChangesCallCount);
    }

    [Fact]
    public async Task Unlimited_is_not_saved_on_a_key_that_does_not_allow_it()
    {
        var draft = new Draft();

        var result = await draft.ReplaceAsync(new DraftEntitlementInput("seats.max", "Int", "unlimited", "Seats"));

        Assert.Equal("PlanEntitlement.UnlimitedNotAllowed", result.Error.Code);
        Assert.Equal(0, draft.UnitOfWork.SaveChangesCallCount);
    }

    [Fact]
    public async Task Values_in_range_are_saved()
    {
        var draft = new Draft();

        var result = await draft.ReplaceAsync(
            new DraftEntitlementInput("seats.max", "Int", "500", "Seats"),
            new DraftEntitlementInput("communication.max_meeting_minutes", "Int", "480", "Meeting length")
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        Assert.Equal(1, draft.UnitOfWork.SaveChangesCallCount);
        Assert.Equal(["communication.max_meeting_minutes=480", "seats.max=500"], draft.CurrentEntitlements());
    }

    private sealed class Draft
    {
        private readonly SubscriptionPlan _plan = AddOnTestCatalog.PlanWith("growth", ["customers"]);
        private readonly SubscriptionPlanVersion _version;

        public Draft()
        {
            _version = _plan.OpenDraft(14, [], Guid.Empty, DateTime.UtcNow).Value;
            EntitlementsBefore = CurrentEntitlements();
        }

        public FakeUnitOfWork UnitOfWork { get; } = new();
        public string[] EntitlementsBefore { get; }

        public string[] CurrentEntitlements() =>
            _version
                .Entitlements.Select(e => $"{e.Key.Value}={e.DefaultValue}")
                .OrderBy(line => line, StringComparer.Ordinal)
                .ToArray();

        public Task<BuildingBlocks.Results.Result> ReplaceAsync(params DraftEntitlementInput[] entitlements) =>
            ReplaceDraftVersionHandler.Handle(
                new ReplaceDraftVersionCommand(
                    _plan.Id,
                    _version.Id,
                    [],
                    [],
                    entitlements,
                    [new DraftPriceTierInput("Monthly", 1, null, 49m, "USD")],
                    14,
                    ["Monthly"],
                    Guid.NewGuid()
                ),
                new InMemoryPlanRepo(_plan),
                new FakeModuleRepo(AddOnTestCatalog.Modules(["customers"])),
                UnitOfWork,
                new InMemoryCatalogAuditLog(),
                new FakeCorrelationContext(),
                NullLogger<SubscriptionPlan>.Instance,
                new CapturingMessageBus(),
                CancellationToken.None
            );
    }
}
